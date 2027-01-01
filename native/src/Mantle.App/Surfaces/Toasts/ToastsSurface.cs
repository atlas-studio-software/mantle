using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Corners;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Toasts;
using Mantle.Core.Look;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Toasts;

// Mantle's notification banners: the native form of ui/toasts (index.html, toasts.css, toasts.js).
//
// THE WINDOW: made on the first banner and closed IdleCloseMs after the last one went (the user's RAM rule, as
// Electron's), never activated (WS_EX_NOACTIVATE), raised above everything on every new card (WindowKinds.Raise). It is
// 392 DIP wide (a 360 card + 16 each side) and as tall as the stack plus 16 below and 8 above, at the bottom right of
// the primary work area, its bottom above the bar's pill when the pill reaches the corner (ToastsCore.Spot). Electron's
// window is a tall column SHAPED to the stack; native sizes the window to the stack (Electron's own no-shape road).
//
// THE STACK: newest nearest the corner, older above, at most Max on screen (Mantle's own first: never under "+N more"),
// the rest as "+N more" on top. A card comes in from 12 DIP right with a fade over --m-dur-s (320 ms; reduced motion:
// the fade only), leaves the same way over 45 % of it, and is gone OutMs later. Each leaves LifeMs after it came on
// screen; a sticky one (alarm, reminder, call; Mantle's own) waits for you. Hovering the stack holds every timer;
// leaving gives each at least ResumeMs more. A hidden card older than StaleMs is dropped (it is in the list).
//
// --test: the window follows TestQuiet unless MANTLE_TEST_VISIBLE=1. A surface.show in a --test run runs the next step
// of MANTLE_TEST_TOASTS (a JSON list: {"cmd":"testShow"|"testOwn"|"testIds", ...args}; "at":[x,y] in a step places the
// window's bottom right there, physical px), so the UI tests and the screenshot pairs never touch Windows' own
// notifications. A surface.hide takes every card down. MANTLE_TEST_TOASTS_DRAWFAIL=1 makes every new card fail to draw.
//
// THE GLIDE: the bar says when it starts to come or go (BarMotion), and the window itself moves with it, frame by frame,
// only for that long (BannerGlide; nothing is drawn or laid out again, the glass follows the window). Cards that stay
// slide to their new place when another comes or goes (Slide); a shorter window waits for that slide. What else stands in
// the corner (CornerOccupants: the screenshot card, Clips' record panel) has the banners above it, at once, not gliding.
[Surface("toasts", AtStart = true)]
internal sealed class ToastsSurface : ISurface
{
    const double WinW = 392, CardW = 360, Pad = 16, RoomTop = 8, ShadowPad = 40;
    const int LifeMs = BannerStack.LifeMs, OutMs = BannerStack.OutMs, InMs = BannerStack.InMs, IdleCloseMs = 30000, CopiedMs = 2500, LifeSlackMs = 5000;
    /// The approved look (atlas-studio mantle-bar toasts.css); the Electron screenshot pairs keep Electron's sizes.
    static bool Old => Mantle.App.Shell.Glass.DesktopGlass.ElectronLook;
    static FontFamily? _textFont;
    static FontFamily TextFont => _textFont ??= new("Segoe UI Variable Text, Segoe UI Variable, Segoe UI");   // a XAML object: made at its first use, on the UI thread
    static FontFamily? _monoFont;
    static FontFamily MonoFont => _monoFont ??= new("Consolas");   // a XAML object: made at its first use, on the UI thread
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'";

    sealed class Item
    {
        public ToastCard B = null!;
        public Grid El = null!;       // the card with its ring and soft shadow: what is laid out, slides and fades
        public BannerBox Box = null!;   // the card itself: what a screen reader is told about, so its rectangle holds no shadow
        public Border Face = null!, Ring = null!, Lip = null!;
        public Mantle.App.Shell.Glass.GlassLayer? Glass;   // the see-through look (look.md SEE-011); null with MANTLE_TEST_GLASS=electron
        public bool GlassUp;                               // the picture is painted, so the face's own fill is off
        public Image Shadow = null!;
        public string ShadowKey = "";                      // the shadow it has or waits for, "" = none
        public Button X = null!;
        public TextBlock? Note, Say;
        public StackPanel? Buttons;                        // its row of buttons: an alarm's all rest while one is answered
        public Storyboard? Life, Slide;                    // an alarm's time left, drawn as a shrinking line; progress with no percent
        public DispatcherQueueTimerHandle? LifeT;
        public readonly List<string> Said = new();         // an alarm's warn lines so far (Noted)
        public readonly long N = ++_made;                  // a new card may carry the id of one still leaving
        static long _made;
        public bool Shown, Leaving, Told;
        public double Left = LifeMs, At, Due;
        public DispatcherQueueTimerHandle? Timer, SayT;
        public readonly HashSet<string> Pending = new();
    }

    ISurfaceContext _ctx = null!;
    Window? _win;
    IntPtr _hwnd;
    Grid _root = null!;
    StackPanel _stack = null!;
    Button? _more;
    Grid? _moreSlot;   // what stands in the stack for it: this slides, the button in it gives under a press (kept: a child does not hold its parent)
    // the banners' own brushes (Shell/Levitate/OwnedInk.cs, the R3 windows' rule): one kept brush per token (K), shared by
    // every card; a button's Resources keys are written ONCE, when it is made (SmallButton, MoreButton, Build's Close),
    // before it is in the window; a theme change repaints them IN PLACE (SetTheme) and writes no Resources key. The fills
    // computed from two tokens (Lift, the light face) are owned too: Lifts sets their Color.
    OwnedInk _ink = null!;
    readonly Dictionary<string, SolidColorBrush> _kept = new(StringComparer.Ordinal);
    readonly SolidColorBrush _plainOver = new(), _plainPress = new(), _moreFace = new(), _moreOver = new();
    readonly List<Item> _items = new();   // newest first
    readonly List<IDisposable> _subs = new();
    bool _dark, _hover, _visible;
    int _steps;
    (int X, int Y)? _at;
    DispatcherQueueTimerHandle? _idle;
    string _lastLayout = "", _stands = "";
    string? _heldWhy;                 // there is no room above the corner: the banners are off the screen until there is
    readonly long _t0 = System.Diagnostics.Stopwatch.GetTimestamp();
    readonly BannerGlide _glide = new(BannerGlide.Sampled(BarWindow.SpringCurve), false);
    BannerCorner? _corner;            // the corner the window stands in (null: a test's own place)
    double _px = 1, _hDip, _wantDip;  // the window's scale and height; the shorter height it takes once the cards have slid
    int _x, _bottom, _hPx;            // _hPx: the window's own height, not the cards' (Stand)
    const int DrawnMs = 50;           // the window's region and the picture in it reach the screen a frame apart, either one first
    string _cutKey = "";              // the region the window has ("": none)
    bool _uncut, _relaid;             // Windows refused this window a region; the cards' glass is lined up after the next layout
    readonly Slip _slip = new();      // on the way to a new place for something that is not the bar
    bool _slides;
    bool _gliding, _early;            // _early: made for a toast on its way, no banner yet
    IDisposable? _shrink;             // a shorter height is on its way
    DispatcherQueueTimerHandle? _drop, _tell;
    Mantle.App.Shell.Popups.PopupWatch? _esc;   // Esc in any app, only while an alarm card is up (WatchEsc)
    bool _escOn;

    public bool Shown => _visible;

    double Now => System.Diagnostics.Stopwatch.GetElapsedTime(_t0).TotalMilliseconds;

    // ------------------------------------------------------------------ create

    public void Create(ISurfaceContext ctx)
    {
        _ctx = ctx;
        _ink = new OwnedInk(_dark, ctx.Log.Line);   // before any card or window: every kept brush comes from here
        Lifts();
        _subs.Add(ctx.On<ThemePayload>("theme", t => SetTheme(t.View.Theme == "dark")));
        _subs.Add(ctx.On<ToastsShow>("toasts.show", s => Add(s.Banners)));
        _subs.Add(ctx.On<ToastsIds>("toasts.ids", s => Keep(s.Ids)));
        _subs.Add(ctx.On<ToastsUpdate>("toasts.update", u => Update(u.Banner)));
        _subs.Add(ctx.On<ToastsDrop>("toasts.drop", d => { var it = Card(d.Id); if (it != null) Leave(it, "its poster dropped it"); }));
        _subs.Add(ctx.On<ToastsComing>("toasts.coming", c => Early(c.On)));
        _subs.Add(CornerOccupants.Live.OnChange(Corner));
        BarPlaced();
        BarMotion.Moving += BarMoves;
        BarMotion.Placed += BarPlaced;
        BarMotion.Popped += Popped;
        ctx.Log.Line("listening; the window is made on the first banner (" + (Host.Quiet ? "test: quiet" : ctx.Test ? "test: visible" : "live") + ")");
        _ = ctx.CallAsync("toasts.ready");
    }

    void MakeWindow()
    {
        if (_win != null) return;
        _root = new Grid { Background = Clear() };
        _stack = new StackPanel { Width = CardW, Spacing = Old ? 8 : 12, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(Pad, RoomTop, Old ? Pad : 12, Pad),
            Background = Clear() };   // the gaps are part of the stack: the pointer crossing one still holds the time
        _stack.PointerEntered += (_, _) => Hover(true);
        _stack.PointerExited += (_, _) => Hover(false);
        _stack.SizeChanged += (_, _) => Layout();
        _stack.LayoutUpdated += (_, _) => Laid();
        _cutKey = ""; _uncut = false; _relaid = false;   // a new window has no region
        AutomationProperties.SetAutomationId(_stack, "stack");
        AutomationProperties.SetName(_stack, "Notifications");
        _root.Children.Add(_stack);
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _win = new Window { Title = "Mantle notifications", Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;
        _win.SystemBackdrop = new Mantle.App.Surfaces.Osd.SeeThroughBackdrop(_ctx.Log.Line);
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        _win.AppWindow.Changed += (_, e) => { if (e.DidPositionChange) foreach (var gi in _items) gi.Glass?.Moved(); };
        int pref = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.HearDisplay(_hwnd, _ctx.Dispatcher, "toasts", DisplayChanged);
        WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
        if (Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        NeverFront.Keep(_win, _hwnd, "the notification cards", _ctx.Log.Line);
        _ctx.Log.Line("window made");
    }

    void CloseWindow(string why)
    {
        _idle?.Dispose(); _idle = null;
        _shrink?.Dispose(); _shrink = null;
        _drop?.Dispose(); _drop = null;
        _tell?.Dispose(); _tell = null;
        StopGlide();
        _early = false; _hover = false; _hDip = 0;
        if (_win == null) return;
        foreach (var it in _items) { it.Timer?.Dispose(); it.SayT?.Dispose(); it.LifeT?.Dispose(); it.Life?.Stop(); it.Slide?.Stop(); it.Glass?.Release(); }
        _items.Clear();
        WatchEsc();
        var w = _win; _win = null; _more = null; _moreSlot = null; _visible = false; _heldWhy = null; _lastLayout = "";
        try { w.Close(); } catch (Exception e) { _ctx.Log.Line("the window did not close cleanly (" + PlatformWords.Kind(e) + ")"); }
        _ctx.Log.Line("window closed (" + why + ")");
    }

    /// A toast is on its way: the window is made now, hidden, so its banner comes up sooner. Off: none came of it.
    void Early(bool on)
    {
        if (!on) { if (_early && _items.Count == 0) CloseWindow("the toast it was made for brought no banner"); _early = false; return; }
        if (_win != null) return;
        try { MakeWindow(); _early = true; }
        catch (Exception e) { _ctx.Log.Line("the early window could not be made (" + e.GetType().Name + "); it is made when the banner comes"); }
    }

    // ------------------------------------------------------------------ the stack (toasts.js)

    static bool Reduced() { try { return !new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled; } catch (Exception) { return false; } }

    void Add(IReadOnlyList<ToastCard> cards)
    {
        if (cards.Count == 0) return;
        if (_ctx.Test && Environment.GetEnvironmentVariable("MANTLE_TEST_TOASTS_DRAWFAIL") == "1") throw new SaidException("a made-up fault (MANTLE_TEST_TOASTS_DRAWFAIL)");
        MakeWindow();
        _early = false;
        _idle?.Dispose(); _idle = null;
        foreach (var b in cards)
        {
            if (Card(b.Id) != null) { Update(b); continue; }
            var it = new Item { B = b, At = Now };
            Build(it);
            _items.Insert(0, it);
            _ctx.Log.Line($"card {b.Id} arrived ({(b.Own ? "Mantle's own" : "an app's")}{(b.Sticky ? ", sticky" : "")})");
        }
        Refresh(true);
    }

    /// Which cards are on screen: Mantle's own first, then the newest apps', at most Max; stale hidden ones go.
    void Refresh(bool raise)
    {
        if (_win == null) return;
        var pick = BannerStack.Pick(_items.Select(i => new StackCard(i.N, i.B.Own, i.Shown, i.Leaving, i.At)).ToList(), Now);
        foreach (var it in _items.Where(i => pick.Stale.Contains(i.N)).ToList()) { _items.Remove(it); it.Glass?.Release(); _ctx.Log.Line($"card {it.B.Id} waited too long for its turn; it is in the list"); }
        // newest nearest the corner: the stack draws top-down, so "+N more" first, then the oldest card
        var want = new List<FrameworkElement>();
        if (pick.More > 0)
        {
            _more ??= MoreButton();
            _moreSlot ??= new Grid { RenderTransform = new TranslateTransform(), HorizontalAlignment = HorizontalAlignment.Right, Children = { _more } };
            string label = $"+{pick.More} more";
            if (_more.Content as string != label)
            {
                _more.Content = label;
                AutomationProperties.SetName(_more, $"{pick.More} more in the notification list");
                ToolTipService.SetToolTip(_more, BannerWords.More(pick.More));
            }
            want.Add(_moreSlot);
        }
        var fresh = new List<Item>();
        foreach (var it in _items.AsEnumerable().Reverse())
        {
            if (!pick.On.Contains(it.N) && !it.Leaving) continue;
            want.Add(it.El);
            if (!it.Shown && !it.Leaving) fresh.Add(it);
        }
        bool moves = _glide.Moving(Now);
        bool held = !want.SequenceEqual(_stack.Children.OfType<FrameworkElement>()) && Slide(want);
        foreach (var it in fresh) { it.Shown = true; Enter(it, held ? DrawnMs : 0); Arm(it); }
        if (raise && pick.On.Count > 0 && _heldWhy == null) { Layout(); if (_heldWhy == null) Reveal(); }   // held back: Place brings them when there is room
        Layout();
        Ride(moves);
        foreach (var it in _items) if (it.Shown && !it.Leaving && _visible) it.Glass?.Up(_dark);   // lined up where the stack put it
        WatchEsc();
        Tell();
    }

    /// The stack takes its new cards, and the ones that stay glide to their new place from where they are drawn now
    /// (toasts.js flip): 240 ms, on their own transform, so nothing is laid out per frame. With reduced motion they are there
    /// at once, but in a stack that grows only DrawnMs later: the window's region grows now and can reach the screen a frame
    /// after the cards, which would cut the ones above off. True: they are held, so a new card must wait as long.
    bool Slide(List<FrameworkElement> want)
    {
        bool reduced = Reduced();
        var was = _visible ? Ups() : new();
        double High(Dictionary<FrameworkElement, double> ups) => ups.Max(p => p.Value + p.Key.ActualHeight);
        double high = was.Count > 0 ? High(was) : 0;
        _stack.Children.Clear();
        foreach (var e in want) _stack.Children.Add(e);
        if (was.Count == 0 || want.Count == 0) return false;
        _stack.UpdateLayout();
        var now = Ups();
        if (reduced && High(now) <= high + 1) return false;
        foreach (var (el, up) in was)
        {
            if (!now.TryGetValue(el, out double at) || el.RenderTransform is not TranslateTransform tr) continue;
            double from = at - up + tr.Y;
            if (Math.Abs(from) <= 1) continue;
            var y = new DoubleAnimationUsingKeyFrames();
            y.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = from });
            if (reduced) y.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(DrawnMs)), Value = 0 });
            else y.KeyFrames.Add(new SplineDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(BannerStack.SlideMs)), Value = 0,
                KeySpline = new KeySpline { ControlPoint1 = new(.22, 1), ControlPoint2 = new(.36, 1) } });
            Storyboard.SetTarget(y, tr); Storyboard.SetTargetProperty(y, "Y");
            new Storyboard { Children = { y } }.Begin();
        }
        return reduced;
    }

    /// How far above the corner each part of the stack stands (DIP): the window hangs from its bottom, so its top says nothing.
    Dictionary<FrameworkElement, double> Ups()
    {
        var at = new Dictionary<FrameworkElement, double>();
        double up = 0;
        foreach (var e in _stack.Children.OfType<FrameworkElement>().Reverse()) { at[e] = up; up += e.ActualHeight + _stack.Spacing; }
        return at;
    }

    /// The card with this banner id that is staying (one on its way out is not it).
    Item? Card(long id) => _items.FirstOrDefault(i => i.B.Id == id && !i.Leaving);

    // ------------------------------------------------------------------ an alarm card (the timer's done pop-up, lane n-timer-notes)

    /// Esc in whatever app has the keyboard answers the newest alarm card, and only Esc: a click outside does nothing. The
    /// card never takes the keyboard. Armed only while such a card is up; a --test run watches nothing unless --test-popwatch.
    void WatchEsc()
    {
        bool want = _items.Any(i => i.B.Alarm && i.Shown && !i.Leaving) && (!_ctx.Test || Host.Args.Has("test-popwatch"));
        if (want == _escOn) return;
        _escOn = want;
        if (!want) { _esc?.Disarm(); return; }
        _esc ??= new Mantle.App.Shell.Popups.PopupWatch(_ctx.Dispatcher, (_, _) => { }, () => {
            if (_items.FirstOrDefault(i => i.B.Alarm && i.Shown && !i.Leaving) is { } it) _ = Act(it, OwnBanners.Esc, null);
        }, _ctx.Log.Line, mouse: false);
        _esc.Arm();
    }

    /// The time an alarm has left: one line that shrinks on the compositor (a scale, so no layout and nothing per frame).
    /// None with reduced motion. An update in place draws it again from where it is.
    void LifeBar(Item it, StackPanel col)
    {
        if (it.B.LifeMs is not { } life) return;
        it.LifeT ??= new DispatcherQueueTimerHandle(_ctx.Dispatcher, life + LifeSlackMs, () => { if (!it.Leaving) Leave(it, "its time was up and its poster never took it away"); });
        it.Life?.Stop(); it.Life = null;
        double left = life - (Now - it.At);
        if (Reduced() || left <= 0) return;
        var scale = new ScaleTransform();
        var bar = new Border { Height = 2, Margin = new Thickness(0, 12, 0, -4), CornerRadius = new CornerRadius(1), RenderTransform = scale, Tag = "acc", IsHitTestVisible = false };
        var a = new DoubleAnimation { From = left / life, To = 0, Duration = TimeSpan.FromMilliseconds(left) };
        Storyboard.SetTarget(a, scale); Storyboard.SetTargetProperty(a, "ScaleX");
        it.Life = new Storyboard { Children = { a } };
        it.Life.Begin();
        col.Children.Add(bar);
    }

    List<Item> Live() => _items.Where(i => !i.Leaving).ToList();

    /// <paramref name="after"/>: ms it stays unseen first, while the cards above are still held where it will stand (Slide).
    void Enter(Item it, int after)
    {
        bool reduced = Reduced();
        var tr = (TranslateTransform)it.El.RenderTransform;
        var sb = new Storyboard();
        if (!reduced)
        {
            var x = new DoubleAnimation { From = 12, To = 0, Duration = TimeSpan.FromMilliseconds(InMs), EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 } };
            Storyboard.SetTarget(x, tr); Storyboard.SetTargetProperty(x, "X"); sb.Children.Add(x);
        }
        Timeline o = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(reduced ? 120 : InMs * .4) };
        if (after > 0)
        {
            var wait = new DoubleAnimationUsingKeyFrames();   // not a BeginTime: until that the card would be there in full
            foreach (var (ms, v) in new[] { (0, 0d), (after, 0d), (after + 120, 1d) }) wait.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), Value = v });
            o = wait;
        }
        Storyboard.SetTarget(o, it.El); Storyboard.SetTargetProperty(o, "Opacity"); sb.Children.Add(o);
        sb.Begin();
    }

    /// The new cards, told to a screen reader once each. Not as they come: the first one's window is still hidden then, and a
    /// reader hooks a window only after it is on the screen, so it would hear nothing. Held back: told when they are seen.
    void Tell()
    {
        if (!_visible || _tell != null || !_items.Any(Untold)) return;
        _tell = new DispatcherQueueTimerHandle(_ctx.Dispatcher, TellMs, () => {
            _tell = null;
            if (_win == null || !_visible) return;
            foreach (var it in _items.Where(Untold).ToList()) { it.Told = true; it.Box.Announce(); }
        });
    }
    static bool Untold(Item it) => it.Shown && !it.Leaving && !it.Told;
    const int TellMs = 500;

    void Arm(Item it)
    {
        it.Timer?.Dispose(); it.Timer = null;
        if (it.B.Sticky || _hover || it.Leaving) return;
        it.Due = Now + it.Left;
        it.Timer = new DispatcherQueueTimerHandle(_ctx.Dispatcher, (int)it.Left, () => Leave(it, "its time was up"));
    }

    void Hover(bool on)
    {
        if (_hover == on) return;
        _hover = on;
        foreach (var it in _items)
        {
            if (!it.Shown || it.Leaving || it.B.Sticky) continue;
            if (on) { it.Timer?.Dispose(); it.Timer = null; it.Left = BannerStack.Hold(it.Due, Now); }
            else { it.Left = BannerStack.Resume(it.Left); Arm(it); }
        }
    }

    void Leave(Item it, string why)
    {
        if (it.Leaving || !_items.Contains(it)) return;
        it.Leaving = true;
        it.Timer?.Dispose(); it.Timer = null;
        it.LifeT?.Dispose(); it.LifeT = null;
        it.Slide?.Stop(); it.Slide = null;
        WatchEsc();
        _ctx.Log.Line($"card {it.B.Id} left ({why})");
        if (!it.Shown) { _items.Remove(it); it.Glass?.Release(); Refresh(false); return; }
        bool reduced = Reduced();
        var sb = new Storyboard();
        double ms = InMs * .45;
        if (!reduced)
        {
            var x = new DoubleAnimation { To = 12, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            Storyboard.SetTarget(x, it.El.RenderTransform); Storyboard.SetTargetProperty(x, "X"); sb.Children.Add(x);
        }
        var o = new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(reduced ? 120 : ms) };
        Storyboard.SetTarget(o, it.El); Storyboard.SetTargetProperty(o, "Opacity"); sb.Children.Add(o);
        it.El.IsHitTestVisible = false;
        sb.Begin();
        // never waits on an animation event: a timer takes the card out (toasts.js OUT_MS)
        _ = new DispatcherQueueTimerHandle(_ctx.Dispatcher, OutMs, () => { _items.Remove(it); it.Glass?.Release(); Refresh(false); });
    }

    void Keep(IReadOnlyList<long> ids)
    {
        var keep = ids.ToHashSet();
        foreach (var it in _items.ToList()) if (!keep.Contains(it.B.Id)) Leave(it, "its notification is gone from the list");
    }

    void Update(ToastCard b)
    {
        var it = Card(b.Id);
        if (it == null) return;
        it.B = b;
        Fill(it);
        Paint(it);
        _ctx.Log.Line($"card {b.Id} updated in place");
    }

    /// toasts.layout {h, count}: the stack's height from the window's bottom plus RoomTop; the window follows.
    void Layout()
    {
        if (_win == null) return;
        int count = Live().Count(i => i.Shown);
        if (count == 0 && !_items.Any(i => i.Leaving))
        {
            Win32.ShowWindow(_hwnd, 0); foreach (var gi in _items) gi.Glass?.Down();
            _visible = false; _heldWhy = null; _hDip = 0;
            _hover = false;   // the pointer never "leaves" a card that went away under it, and the next banner must have its time
            _shrink?.Dispose(); _shrink = null;
            StopGlide();
            Report(0, 0);
            _idle ??= new DispatcherQueueTimerHandle(_ctx.Dispatcher, IdleCloseMs, () => { _idle = null; if (Live().Count == 0) CloseWindow($"no banner for {IdleCloseMs / 1000} s"); });
            return;
        }
        if (!_visible) WindowScale.Follow(_hwnd, _ctx.Log.Line);   // before the measure: text is rounded to the window's own pixels
        _stack.Measure(new global::Windows.Foundation.Size(CardW, double.PositiveInfinity));
        double h = _stack.DesiredSize.Height + RoomTop + Pad;
        int wait = BannerStack.ShrinkAfter(_hDip, h, Reduced());
        bool still = wait == 0 && h < _hDip && _cutKey != "";   // no slide to wait for, only the picture of the cards at their new place
        _relaid = true;
        if (_visible && (still || wait > 0))
        {
            // the cards above slide down first (with animations off: are drawn there), so the window keeps its height until then
            if (_shrink == null || h != _wantDip)
            {
                _shrink?.Dispose(); _wantDip = h;
                _shrink = still ? new AfterDrawn(_ctx.Dispatcher, DrawnMs, Shorter) : new DispatcherQueueTimerHandle(_ctx.Dispatcher, wait, Shorter);
            }
            Place(_hDip);
        }
        else { _shrink?.Dispose(); _shrink = null; _hDip = h; Place(h); }
        Report(h, count);

        void Shorter() { _shrink = null; _hDip = 0; Layout(); }
    }

    void Report(double h, int count)
    {
        // Mantle's own cards that are really on the screen: a poster hears it (OwnBanners.Drew)
        var own = _visible ? _items.Where(i => i.B.Own && i.Shown && !i.Leaving).ToList() : new List<Item>();
        string key = $"{Math.Ceiling(h)}:{count}:{string.Join(",", own.Select(i => i.N))}";
        if (key == _lastLayout) return;
        _lastLayout = key;
        _ = _ctx.CallAsync("toasts.layout", new JsonObject { ["h"] = Math.Ceiling(h), ["count"] = count, ["own"] = new JsonArray(own.Select(i => (JsonNode?)JsonValue.Create(i.B.Id)).ToArray()) });
    }

    // ------------------------------------------------------------------ the window's place

    /// The screenshot card or the record panel came, moved, changed its size or went: the banners that are up follow.
    void Corner(string why)
    {
        if (_win == null || !(_visible || _heldWhy != null)) return;
        string was = _stands;
        _slides = _visible && !Reduced();
        try { Layout(); } finally { _slides = false; }
        if (_visible && was != _stands) _ctx.Log.Line($"banners moved: {why} (now above {_stands})");
        if (_visible && _slip.Moving(Now)) Draw();
    }

    /// The bar's own pop-up opened under them, changed its size or closed (BAR-127).
    void Popped() => Corner(BarMotion.Popup == null ? "the bar's pop-up closed" : "a pop-up of the bar is open");

    void Draw() { if (!_gliding) { _gliding = true; CompositionTarget.Rendering += Glide; } }

    /// The display changed its size or scale: the banners that are up are placed again, a hidden window is right for its next one.
    void DisplayChanged(string why)
    {
        if (_win == null) return;
        _ctx.Log.Line($"{why}: {Win32.GetDpiForWindow(_hwnd)} dpi, {(_visible ? "a banner is up" : "no banner up")}");
        WindowScale.Follow(_hwnd, _ctx.Log.Line);
        if (_visible || _heldWhy != null) Layout();
    }

    void Place(double hDip)
    {
        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        int w = (int)Math.Ceiling(WinW * scale);
        int x, bottom, h = (int)Math.Ceiling(hDip * scale);
        _corner = null; _px = scale;
        if (_at is { } a) { x = a.X - w; bottom = a.Y; }
        else
        {
            var area = DisplayArea.Primary;
            if (area == null || area.WorkArea.Width <= 0) { x = 0; bottom = h; _ctx.Log.Line("the primary display reports no size; the banners open at its top left"); }
            else
            {
                var wa = area.WorkArea;
                // the bar's pill at rest with the gap under it, whether the bar is up or not: the glide needs both heights
                var bar = BarMotion.Now?.Geometry;
                var corner = BannerGlide.Corner(new SpotRect(wa.X / scale, wa.Y / scale, wa.Width / scale, wa.Height / scale), (int)WinW, RoomTop,
                    bar is { } g ? new SpotRect(g.Pill.Left / scale, g.Pill.Top / scale, (g.Pill.Right - g.Pill.Left) / scale, (g.Window.Bottom - g.Pill.Top) / scale) : null,
                    bar is { } gp ? (gp.Pill.Bottom - gp.Pill.Top) / scale : 0,
                    ToastsCore.Others(CornerOccupants.Live.List(), popup: BarMotion.Popup is { } u ? new SpotRect(u.Left / scale, u.Top / scale, (u.Right - u.Left) / scale, (u.Bottom - u.Top) / scale) : null), ToastsCore.Others(CornerOccupants.Live.List(), up: false));
                var spot = corner.At(_glide.Up);
                if (spot.Hide)
                {
                    if (_heldWhy != spot.Why) _ctx.Log.Line("banners held back: " + spot.Why + "; they come back when there is room");
                    _heldWhy = spot.Why;
                    Win32.ShowWindow(_hwnd, 0); _visible = false; foreach (var gi in _items) gi.Glass?.Down();
                    _shrink?.Dispose(); _shrink = null;   // nothing is drawn now; the layout that brings them back measures again
                    return;
                }
                _corner = corner;
                _stands = FormattableString.Invariant($"{(spot.Under.Count > 0 ? string.Join(" and ", spot.Under) : "nothing")}, bottom at {corner.Bottom(_glide.Up ? 1 : 0)} DIP");
                x = (int)Math.Round(spot.X * scale);
                double stands = corner.Bottom(_glide.At(Now));
                if (_slides) _slip.Start(_bottom / scale - stands, Now);
                bottom = (int)Math.Round((stands + _slip.At(Now)) * scale);
                h = Math.Min(h, (int)Math.Round(spot.Height * scale) + (int)Math.Ceiling(RoomTop * scale));
            }
        }
        _x = x; _bottom = bottom;
        Stand(x, bottom, w, h);
        if (_heldWhy == null) return;
        _heldWhy = null;
        _ctx.Log.Line("banners back: there is room above the corner again");
        Reveal();
        foreach (var it in _items) if (it.Shown && !it.Leaving) it.Glass?.Up(_dark);
    }

    /// The window is as tall as the display and a region leaves only the cards' part of it, its lowest `h` px. A window that
    /// grows upward shows its old picture at its new top until the next frame is drawn, so the banner that is up would jump;
    /// a region that grows moves nothing. Outside it a click goes to the app under it. A display above the primary one would
    /// show the rest of the window's place, and Windows may refuse the region: then the window is only as tall as its cards.
    void Stand(int x, int bottom, int w, int h)
    {
        int full = _uncut || GetSystemMetrics(77 /* SM_YVIRTUALSCREEN */) < 0 ? h : Math.Max(h, GetSystemMetrics(1 /* SM_CYSCREEN */));
        if (full == h && _cutKey != "") { SetWindowRgn(_hwnd, IntPtr.Zero, true); _cutKey = ""; }
        Put(full);
        if (full == h || Cut(w, full, h)) return;
        _uncut = true; _cutKey = "";
        SetWindowRgn(_hwnd, IntPtr.Zero, true);   // no region at all rather than an old one that cuts a card off
        Put(h);
        _ctx.Log.Line("Windows did not take the window's region, so the window is as tall as its cards: a banner that is up may flicker when another comes");

        void Put(int high)
        {
            _hPx = high;
            Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, bottom - high, w, high, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        }
    }

    /// Only the lowest `h` px of the window are there. False: Windows refused.
    bool Cut(int w, int full, int h)
    {
        string key = $"{w} {full} {h}";
        if (key == _cutKey) return true;
        IntPtr rgn = CreateRectRgn(0, full - h, w, full);
        if (rgn == IntPtr.Zero) return false;
        if (SetWindowRgn(_hwnd, rgn, true) == 0) { Win32.DeleteObject(rgn); return false; }   // taken: Windows owns it from here
        _cutKey = key;
        return true;
    }

    /// The cards were laid out: their glass shows the piece of the desktop behind their new place (the window itself does not
    /// move when the stack grows, so AppWindow.Changed says nothing).
    void Laid()
    {
        if (!_relaid) return;
        _relaid = false;
        foreach (var it in _items) it.Glass?.Moved();
    }

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);

    /// The bar starts to come or go. No banner up: only the height is kept, so one that comes meanwhile starts from it.
    void BarMoves(bool up, int ms)
    {
        _glide.Go(up, ms, Now, Reduced());
        _drop?.Dispose(); _drop = null;
        if (_win == null || !(_visible || _heldWhy != null)) return;
        bool moves = _glide.Moving(Now);
        Layout();
        Ride(moves);
    }

    /// What is up goes the rest of the way with the bar, also a banner that came after the bar had started.
    /// <paramref name="moves"/>: asked before the layout: a slow one may outlast the hold, and has then drawn them held.
    void Ride(bool moves)
    {
        if (!moves || !(_visible || _heldWhy != null)) return;
        if (!_glide.Steps) { Draw(); return; }
        // reduced motion: one step, once the bar has faded; nothing runs until then. The timer ends the hold itself: it may fire
        // a hair before the clock says so, and a layout that still finds them held is the last one
        _drop ??= new DispatcherQueueTimerHandle(_ctx.Dispatcher, _glide.Left(Now), () => { _drop = null; _glide.Go(_glide.Up, 0, Now, false); Layout(); });
    }

    /// The bar was measured again, made or closed.
    void BarPlaced()
    {
        bool up = BarMotion.Now?.Up ?? false;
        if (up != _glide.Up) _glide.Go(up, 0, Now, false);
        if (_win != null && (_visible || _heldWhy != null)) Layout();
    }

    /// One frame of the glide: the window moves, nothing else is touched.
    void Glide(object? s, object e)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        if (_win == null || !_visible || _corner == null || !_glide.Moving(Now) && !_slip.Moving(Now)) { StopGlide(); if (_win != null && _visible) Layout(); return; }
        int bottom = (int)Math.Round((_corner.Bottom(_glide.At(Now)) + _slip.At(Now)) * _px);
        if (bottom == _bottom) return;
        _bottom = bottom;
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, _x, bottom - _hPx, 0, 0, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER | Win32.SWP_NOSIZE);
    }

    void StopGlide() { if (_gliding) { _gliding = false; CompositionTarget.Rendering -= Glide; } }

    void Reveal()
    {
        if (_win == null) return;
        IntPtr over = Win32.GetForegroundWindow();
        if (over == _hwnd) over = IntPtr.Zero;
        QuietShow.Show(_win, _hwnd, FrontKind.Never, "toasts");
        WindowKinds.StripFrame(_hwnd);
        _visible = true;
        Tell();
        WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "toasts", over, (ok, why) => { if (_ctx.Test) _ctx.Log.Line(ok ? "raised: on top of everything" + (over != IntPtr.Zero ? " (above the app in front)" : "") : "raised: NOT on top: " + why); });
    }

    // ------------------------------------------------------------------ one card (toasts.css .toast)

    void Build(Item it)
    {
        var b = it.B;
        it.El = new Grid { Width = CardW, RenderTransform = new TranslateTransform(), Opacity = 0 };
        it.Box = new BannerBox { Press = b.Own ? null : () => Click(it) };
        AutomationProperties.SetLiveSetting(it.Box, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(it.Box, "toast-" + b.Id);
        it.Shadow = new Image { IsHitTestVisible = false, Stretch = Stretch.Fill, Margin = new Thickness(-ShadowPad), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        it.Ring = new Border { BorderThickness = new Thickness(1), Margin = new Thickness(-1), IsHitTestVisible = false };
        it.Face = new Border { Padding = Old ? new Thickness(12, 10, 12, 12) : new Thickness(16, 12, 12, 16) };
        it.Lip = new Border { BorderThickness = new Thickness(0, 1, 0, 0), IsHitTestVisible = false };
        it.Box.Children.Add(it.Face); it.Box.Children.Add(it.Lip);
        // what gives a little under a press: a part of its own inside the card, so it never meets the slide on the card itself
        var part = new Grid { RenderTransform = new ScaleTransform(), RenderTransformOrigin = new(.5, .5) };
        part.Children.Add(it.Shadow); part.Children.Add(it.Ring); part.Children.Add(it.Box);
        it.El.Children.Add(part);
        if (!Mantle.App.Shell.Glass.DesktopGlass.ElectronLook) {
            // the card paints the desktop still lined up with the screen under its own rows' tint; no still: its own face
            Mantle.App.Shell.Glass.GlassLayer? gl = null;
            gl = it.Glass = new Mantle.App.Shell.Glass.GlassLayer("toast " + it.B.Id, _hwnd, new CornerRadius(D("LgRPop")), Mantle.App.Shell.Glass.GlassLayer.At(_hwnd, () => gl!.Picture),
                plain => { it.GlassUp = !plain; it.Face.Background = plain ? Face() : null; });
            it.Box.Children.Insert(0, gl.Tint);
            it.Box.Children.Insert(0, gl.Picture);
        }
        it.El.SizeChanged += (_, _) => Shade(it);
        it.El.PointerEntered += (_, _) => it.X.Opacity = 1;   // each card shows its own X
        it.El.PointerExited += (_, _) => it.X.Opacity = it.B.Sticky ? 1 : 0;
        it.Face.PointerEntered += (_, _) => { if (!it.B.Own) it.Face.Background = it.GlassUp ? B("LgHover") : Lift(Face(), "LgHover"); };
        it.Face.PointerExited += (_, _) => it.Face.Background = it.GlassUp ? null : Face();
        it.Face.Tapped += (_, e) => { if (e.OriginalSource is DependencyObject d && Inside(d, it.X)) return; Click(it); };
        double xs = Old ? 22 : 28;
        it.X = new Button { Width = xs, Height = xs, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), Margin = Old ? new Thickness(0, 0, -4, 0) : new Thickness(0, -4, -4, -4), BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6), Content = Glyph("M6 6l8 8M14 6l-8 8", "LgInk2"), IsTabStop = false, Opacity = b.Sticky ? 1 : 0 };
        it.X.Resources["ButtonBackgroundPointerOver"] = K("LgHover");   // once, before the card is in the window
        it.X.Resources["ButtonBackgroundPressed"] = K("LgPress");
        AutomationProperties.SetAutomationId(it.X, "x-" + b.Id);
        AutomationProperties.SetName(it.X, "Close");
        ToolTipService.SetToolTip(it.X, BannerWords.Close(b));
        it.X.Click += (_, _) => Close(it);
        if (!b.Own) Pressing(it.El, (ScaleTransform)part.RenderTransform, .985, it.X);   // after its X is made: a press on that is not one on the card
        Fill(it);
        Paint(it);
    }

    static bool Inside(DependencyObject d, DependencyObject outer)
    {
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p)) if (p == outer) return true;
        return false;
    }

    /// The card's content from its banner (again on an update in place).
    void Fill(Item it)
    {
        var b = it.B;
        var col = new StackPanel();
        it.Note = null;
        it.Slide?.Stop(); it.Slide = null;
        // the app line: icon, name, age, close
        var head = new Grid { Height = 20, Margin = new Thickness(0, 0, 0, Old ? 6 : 8), ColumnSpacing = Old ? 7 : 8 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        head.Children.Add(Icon(b));
        var app = Text(b.App, 12, true, "LgInk2"); app.TextTrimming = TextTrimming.CharacterEllipsis; app.VerticalAlignment = VerticalAlignment.Center; AutomationProperties.SetAutomationId(app, "app-" + b.Id);
        Grid.SetColumn(app, 1); head.Children.Add(app);
        if (!b.Own) { var when = Text("now", 11, false, "LgInk3"); when.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(when, 2); head.Children.Add(when); }
        Grid.SetColumn(it.X, 3);
        if (it.X.Parent is Panel old) old.Children.Remove(it.X);
        it.X.Visibility = b.Alarm ? Visibility.Collapsed : Visibility.Visible;   // an alarm's own Dismiss is its way out
        head.Children.Add(it.X);
        col.Children.Add(head);
        // the message: logo, title (2 lines), body (3; Mantle's own 5), attribution
        var main = new Grid { ColumnSpacing = 10 };
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var lb = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(b.LogoCircle ? 18 : 6), VerticalAlignment = VerticalAlignment.Top, Tag = "sunk" };
        if (BannerPicture.Of(b.Logo, () => lb.Visibility = Visibility.Collapsed) is { } logo) { lb.Child = new Image { Source = logo, Stretch = Stretch.UniformToFill }; main.Children.Add(lb); }
        var text = new StackPanel();
        Grid.SetColumn(text, 1);
        if (!string.IsNullOrEmpty(b.Title)) { var t = Text(b.Title, 13, true, b.Own && b.Tone == "error" ? "LgDanger" : "LgInk"); t.LineHeight = 18; t.MaxLines = 2; t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.CharacterEllipsis; AutomationProperties.SetAutomationId(t, "title-" + b.Id); if (b.Alarm) ToolTipService.SetToolTip(t, b.Title); text.Children.Add(t); }
        if (!string.IsNullOrEmpty(b.Body)) { var t = Text(b.Body, Old ? 12.5 : 13, false, "LgInk2"); t.LineHeight = Old ? 17 : 18; t.MaxLines = b.Own ? 5 : 3; t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.CharacterEllipsis; t.Margin = new Thickness(0, Old ? 1 : 0, 0, 0); AutomationProperties.SetAutomationId(t, "body-" + b.Id); text.Children.Add(t); }
        if (!string.IsNullOrEmpty(b.Attribution)) { var t = Text(b.Attribution, 11, false, Old ? "LgInk3" : "LgInk2"); t.LineHeight = Old ? 15 : 16; t.Margin = new Thickness(0, Old ? 3 : 4, 0, 0); t.TextTrimming = TextTrimming.CharacterEllipsis; AutomationProperties.SetAutomationId(t, "via-" + b.Id); text.Children.Add(t); }
        main.Children.Add(text);
        col.Children.Add(main);
        var ib = new Border { Margin = new Thickness(0, 10, 0, 0), CornerRadius = new CornerRadius(6), MaxHeight = 180 };
        if (BannerPicture.Of(b.Image, () => ib.Visibility = Visibility.Collapsed) is { } pic) { ib.Child = new Image { Source = pic, Stretch = Stretch.UniformToFill }; col.Children.Add(ib); }
        if (b.Own) OwnBox(it, col);
        it.Face.Child = col;
        AutomationProperties.SetName(it.Box, BannerWords.Name(b));
        ToolTipService.SetToolTip(it.Face, BannerWords.Card(b));
    }

    /// Mantle's own card: progress, detail with Copy, a note for a failed button, the buttons (primary last).
    void OwnBox(Item it, StackPanel col)
    {
        var b = it.B;
        if (b.Progress is { } pr)
        {
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0), ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var words = Text(pr.Text, 12, false, "LgInk2"); words.TextTrimming = TextTrimming.CharacterEllipsis; row.Children.Add(words);
            AutomationProperties.SetName(words, pr.Pct is double sp ? $"{pr.Text}, {Math.Round(sp)}%" : pr.Text);
            AutomationProperties.SetAutomationId(words, "progress-" + b.Id);   // on the words: a bare Grid has no automation peer, so UIA never sees it
            if (pr.Pct is double pc) { var pct = Text($"{Math.Round(pc)}%", 12, false, "LgInk3"); Grid.SetColumn(pct, 1); row.Children.Add(pct); }
            col.Children.Add(row);
            var bar = new Grid { Height = 3, Margin = new Thickness(0, 5, 0, 0), CornerRadius = new CornerRadius(2), Tag = "sunk" };
            var fill = new Border { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), Tag = b.Tone == "error" ? "danger" : "ink3" };
            bar.SizeChanged += (_, _) => { if (pr.Pct is double p) fill.Width = bar.ActualWidth * Math.Clamp(p, 0, 100) / 100; else Unknown(it, bar, fill); };
            bar.Children.Add(fill);
            col.Children.Add(bar);
        }
        if (!string.IsNullOrEmpty(b.Detail))
        {
            var box = new Border { Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(9, 7, 9, 7), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), MaxHeight = 112, Tag = "sunk-edge" };
            var tb = new TextBlock { Text = b.Detail, FontFamily = MonoFont, FontSize = 11.5, LineHeight = 16, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Tag = "LgInk" };
            AutomationProperties.SetAutomationId(tb, "detail-" + b.Id);
            box.Child = new ScrollViewer { Content = tb, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            col.Children.Add(box);
            var copyRow = new Grid { Height = 22, Margin = new Thickness(0, 3, 0, 0), ColumnSpacing = 8 };
            copyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            copyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            it.Say = Text("", 11, false, "LgInk3"); it.Say.TextAlignment = TextAlignment.Right; it.Say.VerticalAlignment = VerticalAlignment.Center;
            copyRow.Children.Add(it.Say);
            var copy = SmallButton("Copy", "copy-" + b.Id, false);
            copy.Height = 22; copy.Margin = new Thickness(0, 0, -4, 0);
            copy.Click += async (_, _) => {
                copy.IsEnabled = false;
                var r = await _ctx.CallAsync("toasts.copy", new JsonObject { ["id"] = b.Id });
                copy.IsEnabled = true;
                string? text = r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("text", out var t) ? t.GetString() : null;
                string? why = r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("reason", out var re) ? re.GetString() : r.Error;
                if (text != null)
                {
                    try { var dp = new global::Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(text); global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); SayOn(it, "Copied", false); }
                    catch (Exception e) { SayOn(it, "Not copied: " + PlatformWords.Why(e), true); }
                }
                else SayOn(it, "Not copied: " + (why ?? "no reason came back"), true);
            };
            Grid.SetColumn(copy, 1); copyRow.Children.Add(copy);
            col.Children.Add(copyRow);
        }
        it.Note = NoteLine(b.Id);
        if (!string.IsNullOrEmpty(b.Note)) Noted(it, b.Note);
        col.Children.Add(it.Note);
        if (b.Actions.Count > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var a in b.Actions.OrderBy(a => a.Primary ? 1 : 0))
            {
                var btn = SmallButton(a.Label, $"act-{b.Id}-{a.Id}", a.Primary);
                btn.IsEnabled = b.Alarm ? it.Pending.Count == 0 : !it.Pending.Contains(a.Id);
                if (a.Tooltip != null) ToolTipService.SetToolTip(btn, a.Tooltip);
                string id = a.Id;
                btn.Click += async (_, _) => await Act(it, id, btn);
                row.Children.Add(btn);
            }
            col.Children.Add(row);
            it.Buttons = row;
        }
        LifeBar(it, col);
    }

    /// No percent: a calm slide across the line (toasts.css own-slide, 1.8 s), or the whole line at 40 % with reduced motion.
    /// It ends with the card (Fill, Leave, Dispose).
    static void Unknown(Item it, Grid bar, Border fill)
    {
        it.Slide?.Stop(); it.Slide = null;
        double w = bar.ActualWidth;
        if (it.Leaving || w <= 0) return;
        if (Reduced()) { fill.Width = w; fill.Opacity = .4; return; }
        fill.Width = w * .32;
        var tr = new TranslateTransform(); fill.RenderTransform = tr;
        bar.Clip = new RectangleGeometry { Rect = new global::Windows.Foundation.Rect(0, 0, w, bar.ActualHeight) };
        var a = new DoubleAnimation { From = -w * .32, To = w, Duration = TimeSpan.FromMilliseconds(1800), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }, RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(a, tr); Storyboard.SetTargetProperty(a, "X");
        it.Slide = new Storyboard { Children = { a } };
        it.Slide.Begin();
    }

    TextBlock NoteLine(long id)
    {
        var n = Text("", 12, false, "LgDanger"); n.TextWrapping = TextWrapping.Wrap; n.Margin = new Thickness(0, 8, 0, 0); n.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(n, "note-" + id);
        return n;
    }

    /// The card's warn line: the newest words show; an alarm's tooltip keeps everything it has said.
    static void Noted(Item it, string words)
    {
        if (it.Note == null) return;
        it.Note.Text = words; it.Note.Visibility = Visibility.Visible;
        if (!it.B.Alarm) return;
        if (!it.Said.Contains(words)) it.Said.Add(words);
        ToolTipService.SetToolTip(it.Note, string.Join("\n", it.Said));
    }

    void Rest(Item it, bool on)
    {
        if (it.Buttons != null) foreach (var c in it.Buttons.Children) if (c is Button b) b.IsEnabled = !on;
    }

    void SayOn(Item it, string words, bool bad)
    {
        if (it.Say == null) return;
        it.SayT?.Dispose();
        it.Say.Text = words;
        it.Say.Foreground = B(bad ? "LgDanger" : "LgInk3");
        _ctx.Log.Line($"card {it.B.Id}: {words}");
        if (!bad) it.SayT = new DispatcherQueueTimerHandle(_ctx.Dispatcher, CopiedMs, () => { if (it.Say != null) it.Say.Text = ""; });
    }

    async System.Threading.Tasks.Task Act(Item it, string action, Button? btn)
    {
        if (it.B.Alarm && it.Pending.Count > 0) return;   // one answer at a time: "+1 min" and "Restart" cannot both be meant
        if (!it.Pending.Add(action)) return;
        if (btn != null) btn.IsEnabled = false;
        if (it.B.Alarm) Rest(it, true);
        var r = await _ctx.CallAsync("toasts.action", new JsonObject { ["id"] = it.B.Id, ["action"] = action });
        it.Pending.Remove(action);
        if (btn != null) btn.IsEnabled = true;
        if (it.B.Alarm) Rest(it, false);
        if (it.B.Alarm && !r.Ok) { Lost(it, action, r.Error); return; }
        bool ok = r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        bool keep = !(r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("keep", out var k) && k.ValueKind == JsonValueKind.False);
        string? why = r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("reason", out var re) && re.ValueKind == JsonValueKind.String ? re.GetString() : r.Error;
        _ctx.Log.Line($"card {it.B.Id}: \"{action}\" answered ok={ok.ToString().ToLowerInvariant()} keep={keep.ToString().ToLowerInvariant()}{(why != null ? " (" + why + ")" : "")}");
        if (!ok && it.Note != null) Noted(it, why ?? "That did not work, and no reason came back.");
        if (!keep) Leave(it, $"its \"{action}\" said so");
    }

    /// The command itself did not get through (its feature stopped): the buttons cannot work, so they rest and the card says
    /// so; Dismiss and Esc still take the card away, which needs nobody (ui/timer/timer.js's lost link).
    void Lost(Item it, string action, string? why)
    {
        _ctx.Log.Line($"card {it.B.Id}: \"{action}\" did not reach Mantle ({why ?? "no reason came back"})");
        if (action is "dismiss" or OwnBanners.Esc) { Leave(it, "dismissed after it lost its link to Mantle"); return; }
        Noted(it, "This pop-up lost its link to Mantle, so its buttons can’t work. Restart Mantle from the tray.");
        Rest(it, true);
        if (it.Buttons?.Children.LastOrDefault() is Button last) last.IsEnabled = true;   // Dismiss, the primary one, is last
    }

    void Close(Item it)
    {
        if (it.B.Own) { _ = Act(it, "close", it.X); return; }
        Leave(it, "the X");   // the toast stays in Windows' list (Windows' X does the same)
    }

    async void Click(Item it)
    {
        if (it.B.Own || it.Leaving || !it.Pending.Add("click")) return;   // Mantle's own card opens nothing; a double click opens once
        var r = await _ctx.CallAsync("toasts.click", new JsonObject { ["id"] = it.B.Id });
        it.Pending.Remove("click");
        _ctx.Log.Line($"card {it.B.Id} clicked: " + (r.Ok ? "opened" : "not opened (" + r.Error + ")"));
        if (r.Ok) { Leave(it, "clicked"); return; }
        if (it.Leaving) return;
        // nothing opened: the card says so and goes with its own time (Electron let it go without a word)
        if (it.Note == null && it.Face.Child is StackPanel col) { it.Note = NoteLine(it.B.Id); col.Children.Add(it.Note); }
        Noted(it, r.Error ?? "That did not open, and no reason came back.");
    }

    Button MoreButton()
    {
        var b = new Button { Height = Old ? 26 : 28, MinHeight = 0, MinWidth = 0, Padding = Old ? new Thickness(11, 0, 11, 0) : new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Right, CornerRadius = new CornerRadius(Old ? 13 : 14), RenderTransform = new ScaleTransform(), RenderTransformOrigin = new(.5, .5),
            BorderThickness = new Thickness(1), FontSize = 12, FontWeight = Old ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Medium, FontFamily = TextFont, IsTabStop = false,
            Background = _moreFace, BorderBrush = K("LgEdgeOut"), Foreground = K("LgInk2") };
        // its lightweight styling, once, before it is in the window (the face and its hover are computed: Lifts)
        b.Resources["ButtonBackgroundPointerOver"] = _moreOver;
        b.Resources["ButtonForegroundPointerOver"] = K("LgInk");
        AutomationProperties.SetAutomationId(b, "more");
        Pressing(b, (ScaleTransform)b.RenderTransform, .97, null);
        b.Click += async (_, _) => {
            var r = await _ctx.CallAsync("toasts.more");
            _ctx.Log.Line("\"+N more\": " + (r.Ok ? "the list opened" : r.Error));
            if (!r.Ok) { b.Content = "Your notifications did not open"; ToolTipService.SetToolTip(b, r.Error); AutomationProperties.SetName(b, "Your notifications did not open. " + r.Error); return; }
            // they are all in the list that is open now; Mantle's own are not, so they stay
            foreach (var it in _items.Where(i => !i.B.Own).ToList()) Leave(it, "the list is open");
        };
        return b;
    }

    /// It gives a little under the pointer (the approved look); not with reduced motion. Drawn with a plain ScaleTransform:
    /// WinUI refuses UIElement.Scale and CenterPoint (E_ACCESSDENIED) on an element that has a RenderTransform, and every card
    /// has one. It is only a look, so whatever goes wrong in it is said once and never leaves the handler: an exception out of
    /// one ends Mantle.
    void Pressing(FrameworkElement el, ScaleTransform part, double to, DependencyObject? not)
    {
        double at = 1;
        void Give(double s)
        {
            if (at == s) return;
            at = s;
            var sb = new Storyboard();
            foreach (var (now, axis) in new[] { (part.ScaleX, "ScaleX"), (part.ScaleY, "ScaleY") })
            {
                var a = new DoubleAnimation { From = now, To = s, Duration = TimeSpan.FromMilliseconds(GiveMs), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                Storyboard.SetTarget(a, part); Storyboard.SetTargetProperty(a, axis);
                sb.Children.Add(a);
            }
            sb.Begin();
        }
        void Only(Action look)
        {
            try { look(); }
            catch (Exception x)
            {
                if (_giveSaid) return;
                _giveSaid = true;
                _ctx.Log.Line($"a press is not drawn on a card ({Mantle.Core.Platform.PlatformWords.Trace(x)}); the press itself goes on");
            }
        }
        el.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) => Only(() => {
            if (Old || Reduced() || (not != null && e.OriginalSource is DependencyObject d && Inside(d, not))) return;
            Give(to);
        })), true);
        var up = new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => Only(() => Give(1)));
        foreach (var ev in new[] { UIElement.PointerReleasedEvent, UIElement.PointerExitedEvent, UIElement.PointerCanceledEvent, UIElement.PointerCaptureLostEvent }) el.AddHandler(ev, up, true);
    }
    const int GiveMs = 120;
    bool _giveSaid;

    Button SmallButton(string label, string id, bool primary)
    {
        var b = new Button { Content = label, Height = 28, MinWidth = 64, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(6),
            FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontFamily = TextFont, BorderThickness = new Thickness(primary ? 0 : 1), IsTabStop = false, Tag = primary ? "primary" : "plain",
            Background = primary ? K("LgAcc") : K("LgSunk"), Foreground = primary ? K("LgAccOn") : K("LgInk"), BorderBrush = K("LgEdgeOut") };
        // its lightweight styling, once, before it is in the card (toasts.css .btn / .btn.primary: hover and press)
        b.Resources["ButtonBackgroundPointerOver"] = primary ? K("LgAccStrong") : _plainOver;
        b.Resources["ButtonBackgroundPressed"] = primary ? K("LgAcc") : _plainPress;
        b.Resources["ButtonForegroundPointerOver"] = b.Foreground;
        b.Resources["ButtonForegroundPressed"] = b.Foreground;
        AutomationProperties.SetAutomationId(b, id);
        return b;
    }

    UIElement Icon(ToastCard b)
    {
        var letter = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, Tag = "tile",
            Child = new TextBlock { Text = BannerWords.Letter(b.App), FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontFamily = TextFont, Tag = b.Tone == "error" && b.Own ? "LgDanger" : "LgInk2" } };
        var box = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        var img = new Image { Width = 16, Height = 16 };
        img.Source = BannerPicture.Of(b.Icon, () => { img.Visibility = Visibility.Collapsed; letter.Visibility = Visibility.Visible; });
        if (img.Source == null) return letter;
        letter.Visibility = Visibility.Collapsed;
        box.Children.Add(letter); box.Children.Add(img);
        return box;
    }

    TextBlock Text(string? s, double size, bool bold, string ink) =>
        new() { Text = s ?? "", FontSize = size, FontFamily = TextFont, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal, Tag = ink };

    UIElement Glyph(string d, string ink)
    {
        var path = (UIElement)Microsoft.UI.Xaml.Markup.XamlReader.Load($"<Path {Ns} Data='{d}' Stroke='{{ThemeResource {ink}}}' StrokeThickness='1.5' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>");
        return new Viewbox { Width = 16, Height = 16, Child = new Canvas { Width = 20, Height = 20, Children = { path } } };   // toasts.css .x svg: viewBox 0 0 20 20 at 16 px
    }

    // ------------------------------------------------------------------ paint (light and dark)

    void Paint(Item it)
    {
        if (_root != null) _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        double r = D("LgRPop");
        it.Face.CornerRadius = new CornerRadius(r);
        it.Face.Background = it.GlassUp ? null : Face();
        it.Glass?.Radius(new CornerRadius(r));
        it.Glass?.Theme(_dark);
        it.Ring.CornerRadius = new CornerRadius(r + 1);
        it.Ring.BorderBrush = B("LgEdgeOut");
        it.Lip.CornerRadius = new CornerRadius(r);
        it.Lip.BorderBrush = _dark ? B("LgLip") : Clear();
        it.X.Background = Clear();
        PaintTree(it.Face);
        Shade(it);
    }

    void PaintTree(DependencyObject d)
    {
        int n = VisualTreeHelper.GetChildrenCount(d);
        if (d is TextBlock t && t.Tag is string ink && ink.StartsWith("Lg", StringComparison.Ordinal)) t.Foreground = K(ink);
        if (d is Border bd)
        {
            switch (bd.Tag as string)
            {
                case "tile": bd.Background = K("LgTile"); break;
                case "sunk": bd.Background = K("LgSunk"); break;
                case "sunk-edge": bd.Background = K("LgSunk"); bd.BorderBrush = K("LgEdgeOut"); break;
                case "ink3": bd.Background = K("LgInk3"); break;
                case "acc": bd.Background = K("LgAcc"); break;
                case "danger": bd.Background = K("LgDanger"); break;
            }
            if (bd.Child != null) PaintTree(bd.Child);
        }
        if (d is Grid g && g.Tag as string == "sunk") g.Background = K("LgSunk");
        // a card's buttons (Tag primary / plain) were dressed once in SmallButton with the kept brushes: nothing is written here
        if (d is Panel pn) foreach (var c in pn.Children) PaintTree(c);
        else if (d is ScrollViewer sv && sv.Content is DependencyObject sc) PaintTree(sc);
        else if (d is Border) { }
        else for (int i = 0; i < n; i++) PaintTree(VisualTreeHelper.GetChild(d, i));
    }

    /// "+N more": dressed once in MoreButton with the kept brushes; its face and hover are computed (Lifts).
    void PaintMore() => Lifts();

    /// The fills computed from two tokens (the light face is --lg-fill-strong three times over; Lift lays a token over
    /// another): the banners' own brushes, so a theme change sets their Color and every button holding them shows it.
    void Lifts()
    {
        _plainOver.Color = Col(Lift(B("LgSunk"), "LgHover"));
        _plainPress.Color = Col(Lift(B("LgSunk"), "LgPress"));
        _moreFace.Color = Col(Face());
        _moreOver.Color = Col(Lift(Face(), "LgHover"));
    }

    /// The theme in effect: the kept brushes take its colours IN PLACE (OwnedInk.Theme), the computed fills too (Lifts),
    /// then each card's own parts (Paint: no Resources key is written). --test says the colours they draw with now.
    void SetTheme(bool dark)
    {
        _dark = dark;
        _ink.Theme(dark);
        Lifts();
        foreach (var it in _items) Paint(it);
        if (_ctx.Test)
        {
            var x = _items.FirstOrDefault()?.X;
            _ctx.Log.Line("theme " + (dark ? "dark" : "light") + ": text ink " + Hex(_ink.Now("LgInk")) + ", text-2 ink " + Hex(_ink.Now("LgInk2"))
                + ", Close hover " + (x == null ? "(no card)" : Ink(x.Resources.TryGetValue("ButtonBackgroundPointerOver", out var xh) ? xh : null))
                + " (" + _ink.Count + " brushes repainted in place)");
        }
    }

    /// The kept brush of a token: made once, the first time it is asked for, then repainted in place by OwnedInk.Theme.
    SolidColorBrush K(string key)
    {
        if (!_kept.TryGetValue(key, out var b)) _kept[key] = b = _ink.Of(key);
        return b;
    }

    static global::Windows.UI.Color Col(Brush b) => b is SolidColorBrush s ? s.Color : default;
    static string Hex(global::Windows.UI.Color? c) => c is { } v ? OwnedInk.Hex(v) : "(none)";
    static string Ink(object? b) => b is SolidColorBrush s ? OwnedInk.Hex(s.Color) : b == null ? "(none)" : b.GetType().Name;

    /// The light drop shadow of one card (--lg-shadow by CssShadow, moving with the card); dark has none (toasts.css).
    /// Drawn off the UI thread: the first one fades in under its card, a later one takes the place of the one before it.
    void Shade(Item it)
    {
        if (_dark || it.El.ActualWidth <= 0) { it.Shadow.Source = null; it.ShadowKey = ""; return; }
        double scale = _root?.XamlRoot?.RasterizationScale ?? 1;
        double w = it.El.ActualWidth + 2 * ShadowPad, h = it.El.ActualHeight + 2 * ShadowPad;
        // the ring (0 0 0 1px edge-out) is part of the box the shadow is cast from
        var box = new CssShadow.Box(ShadowPad - 1, ShadowPad - 1, it.El.ActualWidth + 2, it.El.ActualHeight + 2, D("LgRPop") + 1);
        // the window's own edge round a card that is alone: the shadow is soft up to there, not cut
        var room = _stack.Margin;
        double left = WinW - CardW - room.Right;
        var window = new CssShadow.Box(ShadowPad - left, ShadowPad - room.Top, WinW, it.El.ActualHeight + room.Top + room.Bottom, 0);
        string key = FormattableString.Invariant($"{box}@{scale}");
        if (key == it.ShadowKey) return;
        it.ShadowKey = key;
        CssShadow.Later(_ctx.Dispatcher, "a notification card's shadow", (int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale), scale, new[] { box }, CssShadow.LightLg, (bmp, why) => {
            if (key != it.ShadowKey) return;   // a newer size, or dark by now
            if (bmp == null) { it.ShadowKey = ""; _ctx.Log.Line("a card's shadow could not be drawn (" + why + ")"); return; }
            bool first = it.Shadow.Source == null;
            it.Shadow.Source = bmp;
            if (first) CssShadow.Arrive(it.Shadow);
        }, window);
    }

    /// --hud-face: light = --lg-fill-strong three times over (one flat colour), dark = --lg-fill-pop.
    Brush Face()
    {
        if (_dark) return B("LgFillPop");
        var c = ((SolidColorBrush)B("LgFillStrong")).Color;
        c.A = (byte)Math.Round((1 - Math.Pow(1 - c.A / 255.0, 3)) * 255);
        return new SolidColorBrush(c);
    }

    /// linear-gradient(over, over), under: one flat colour (source-over).
    Brush Lift(Brush under, string overKey)
    {
        var u = (under as SolidColorBrush)?.Color ?? default;
        var o = (B(overKey) as SolidColorBrush)?.Color ?? default;
        double oa = o.A / 255.0, ua = u.A / 255.0, a = oa + ua * (1 - oa);
        if (a <= 0) return Clear();
        byte Mix(byte oc, byte uc) => (byte)Math.Round((oc * oa + uc * ua * (1 - oa)) / a);
        var c = o;   // the two tokens' colours composited: no colour of its own
        c.A = (byte)Math.Round(a * 255); c.R = Mix(o.R, u.R); c.G = Mix(o.G, u.G); c.B = Mix(o.B, u.B);
        return new SolidColorBrush(c);
    }

    /// No colour at all (a default brush is transparent): a hit-testable fill that draws nothing.
    static SolidColorBrush Clear() => new();

    object Tok(string key)
    {
        string theme = _dark ? "Dark" : "Light";
        foreach (var d in Application.Current.Resources.MergedDictionaries)
            if (Find(d, key, theme) is { } v) return v;
        if (_missing.Add(key)) _ctx?.Log.Line($"the theme token {key} is missing from Theme/Tokens.xaml, so that part is drawn clear");
        return new SolidColorBrush();
    }
    static object? Find(ResourceDictionary d, string key, string theme)
    {
        if (d.ThemeDictionaries.TryGetValue(theme, out var td) && td is ResourceDictionary t && t.TryGetValue(key, out var v)) return v;
        foreach (var m in d.MergedDictionaries) if (Find(m, key, theme) is { } x) return x;
        return null;
    }
    readonly HashSet<string> _missing = new();
    Brush B(string key) => Tok(key) as Brush ?? new SolidColorBrush();
    double D(string key) => Tok(key) is double v ? v : 0;

    // ------------------------------------------------------------------ ISurface (the test road)

    public void Show(string why)
    {
        if (!_ctx.Test) { _ctx.Log.Line("show (" + why + "): the banners come from the notification list, not from a show"); return; }
        var steps = TestSteps();
        if (steps == null || _steps >= steps.Count) { _ctx.Log.Line($"show ({why}): no MANTLE_TEST_TOASTS step {_steps + 1} to run"); return; }
        var step = steps[_steps++] as JsonObject ?? new JsonObject();
        if (step["at"] is JsonArray at && at.Count == 2) { try { _at = ((int)at[0]!.GetValue<double>(), (int)at[1]!.GetValue<double>()); } catch (Exception) { } }
        if (step["theme"] is JsonValue tv && tv.TryGetValue<string>(out var th)) SetTheme(th == "dark");
        string cmd = step["cmd"]?.GetValue<string>() ?? "testShow";
        var args = (JsonObject)step.DeepClone();
        args.Remove("cmd"); args.Remove("at"); args.Remove("theme");
        if (cmd == "click" || cmd == "x" || cmd == "act" || cmd == "hover")
        {
            // a step that presses something on a card (the UI tests click through UIA; the pairs need none of this)
            _ctx.Log.Line($"test step {_steps}: {cmd} is for the UI tests' own clicks; nothing done");
            return;
        }
        _ = Run(cmd, args);
        async System.Threading.Tasks.Task Run(string c, JsonObject a)
        {
            var r = await _ctx.CallAsync("toasts." + c, a);
            _ctx.Log.Line($"test step {_steps}: toasts.{c} " + (r.Ok ? "ok" : "failed: " + r.Error));
        }
    }

    static JsonArray? TestSteps()
    {
        var raw = Environment.GetEnvironmentVariable("MANTLE_TEST_TOASTS");
        if (string.IsNullOrWhiteSpace(raw)) return new JsonArray(new JsonObject { ["cmd"] = "testShow" });
        try { return JsonNode.Parse(raw) as JsonArray; } catch (JsonException) { return null; }
    }

    public void Hide(string why)
    {
        foreach (var it in _items.ToList()) Leave(it, "hidden: " + why);
    }

    public void Destroy(string why)
    {
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        BarMotion.Moving -= BarMoves;
        BarMotion.Placed -= BarPlaced;
        BarMotion.Popped -= Popped;
        CloseWindow(why);
        _esc?.Disarm(); _escOn = false;
        _ctx?.Log.Line("destroyed (" + why + ")");
    }
}

/// Runs `then` `ms` after the layout of now was drawn, however late a busy PC draws it. The first tick can belong to the
/// frame that is about to draw this layout; at the second one that frame has been handed to Windows. The handler is on for
/// those two ticks only (one that stays keeps the PC drawing); Dispose takes off whichever of the two is waiting.
internal sealed partial class AfterDrawn : IDisposable
{
    readonly Microsoft.UI.Dispatching.DispatcherQueue _q;
    readonly int _ms;
    readonly Action _then;
    int _ticks;
    bool _on = true;
    DispatcherQueueTimerHandle? _wait;

    public AfterDrawn(Microsoft.UI.Dispatching.DispatcherQueue q, int ms, Action then)
    {
        _q = q; _ms = ms; _then = then;
        CompositionTarget.Rendering += Tick;
    }

    void Tick(object? s, object e)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || !_on || ++_ticks < 2) return;
        Off();
        _wait = new DispatcherQueueTimerHandle(_q, _ms, _then);
    }

    void Off() { if (_on) { _on = false; CompositionTarget.Rendering -= Tick; } }

    public void Dispose() { Off(); _wait?.Dispose(); _wait = null; }
}
