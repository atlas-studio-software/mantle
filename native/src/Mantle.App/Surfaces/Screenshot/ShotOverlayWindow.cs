using System;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Screenshot;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace Mantle.App.Surfaces.Screenshot;

/// <summary>The page of one overlay: takes the keyboard, has a UIA name, and shows a cross or an arrow.</summary>
internal sealed partial class ShotPage : Grid
{
    static InputCursor? _cross, _arrow;
    InputSystemCursorShape? _is;

    public void Cursor(InputSystemCursorShape s)
    {
        if (_is == s) return;
        _is = s;
        ProtectedCursor = s == InputSystemCursorShape.Cross
            ? _cross ??= InputSystemCursor.Create(InputSystemCursorShape.Cross)
            : _arrow ??= InputSystemCursor.Create(InputSystemCursorShape.Arrow);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new LauncherPeer(this, AutomationControlType.Pane);
}

/// <summary>What an overlay window asks of the surface. The window knows its own monitor and nothing about the capture.</summary>
internal interface IShotOverlayHost
{
    void Pressed(ShotOverlayWindow w, string mode);
    void PressedRecord();
    void Cancelled(string why);
    void Picked(ShotOverlayWindow w, PickResult r);
    void Focused(ShotOverlayWindow w, bool on);
    void PointerCame(ShotOverlayWindow w);
}

/// <summary>
/// One monitor's capture overlay: a borderless tool window at the monitor's exact physical rect, with the frozen picture, the
/// region view and the islands over it. Input goes to Core's <see cref="RegionSelector"/>; what a finished pick means is the
/// surface's business (<see cref="IShotOverlayHost"/>).
/// </summary>
internal sealed class ShotOverlayWindow
{
    public const string Title = "Mantle Screenshot";
    const int TransitionsOff = 3;                                    // DWMWA_TRANSITIONS_FORCEDISABLED: no fade or zoom from Windows

    readonly IShotOverlayHost _host;
    readonly Action<string> _log;
    readonly OwnedInk _ink;
    readonly Window _win;
    readonly ShotPage _page = new() { IsTabStop = true, UseSystemFocusVisuals = false, TabFocusNavigation = KeyboardNavigationMode.Cycle };
    readonly Image _picture = new() { Stretch = Stretch.Fill, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    readonly RegionView _region;
    readonly ShotHud _hud;
    WeakReference<WriteableBitmap>? _kept;
    ShotHudState? _shown;
    bool _dark, _firstShown, _here, _rightDown, _closing;

    public int Number { get; }
    public IntPtr Hwnd { get; }
    /// The page's own compositor: it says when what the page drew has been handed over.
    public Microsoft.UI.Composition.Compositor Compositor => Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_page).Compositor;
    public PxRect Rect { get; private set; }
    public double Scale { get; private set; } = 1;
    public RegionSelector? Pick { get; private set; }
    public ShotMonitor? Monitor { get; private set; }
    /// Why this monitor has no picture (its panel says so), or null.
    public string? Problem { get; private set; }
    /// Its picture (or its reason) is painted.
    public bool Ready { get; set; }
    /// It has been put on the screen for this capture.
    public bool Up { get; private set; }

    public ShotOverlayWindow(IShotOverlayHost host, int number, bool dark, Action<string> log)
    {
        _host = host; Number = number; _dark = dark; _log = log;
        _ink = new OwnedInk(dark, log);
        _region = new RegionView(_ink, number, log);
        _hud = new ShotHud(_ink, number, log);
        // Opaque: until its picture is painted the window is only ever cloaked, and behind the picture is the dim's own colour.
        _page.Background = new SolidColorBrush(new global::Windows.UI.Color { A = 255, R = 0x0B, G = 0x0E, B = 0x1A });
        _page.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        AutomationProperties.SetAutomationId(_page, "shot.overlay." + number);
        AutomationProperties.SetName(_page, "Mantle Screenshot, screen " + number);
        _page.Children.Add(_picture); _page.Children.Add(_region); _page.Children.Add(_hud);

        _win = new Window { Title = Title, Content = _page };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        Dwm(Win32.DWMWA_BORDER_COLOR, Win32.DWMWA_COLOR_NONE); Dwm(Win32.DWMWA_WINDOW_CORNER_PREFERENCE, Win32.DWMWCP_DONOTROUND); Dwm(TransitionsOff, 1);
        WindowKinds.Frameless(Hwnd);
        WindowKinds.StripFrame(Hwnd);
        long ex = Win32.GetWindowLongPtr(Hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW;
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;   // TestQuiet: never seen, never clicked, never activated
        Win32.SetWindowLongPtr(Hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Mantle.App.Host.Quiet) Win32.SetLayeredWindowAttributes(Hwnd, 0, 0, Win32.LWA_ALPHA);
        WindowKinds.Cloak(Hwnd, true);

        // Alt+F4 ends the capture like Esc. The window itself is kept: without it every later capture would be Windows' own.
        _win.AppWindow.Closing += (_, a) => { if (_closing) return; a.Cancel = true; _host.Cancelled("Alt+F4"); };
        _win.Activated += (_, e) =>
        {
            bool on = e.WindowActivationState != WindowActivationState.Deactivated;
            if (on && Up && FocusManager.GetFocusedElement(_page.XamlRoot) is null) _page.Focus(FocusState.Programmatic);
            _host.Focused(this, on);
        };
        _page.SizeChanged += (_, _) => Fit();
        _page.LayoutUpdated += (_, _) => { if (Monitor != null) _hud.Settle(_page, View.W, View.H, Scale, _dark); };
        _page.PointerEntered += (_, e) => { _here = true; _host.PointerCame(this); Moved(e); };
        _page.PointerMoved += (_, e) => Moved(e);
        _page.PointerPressed += (_, e) => Pressed(e);
        _page.PointerReleased += (_, e) => Released(e);
        _page.PointerCaptureLost += (_, _) => { if (Pick is { Selecting: true, Done: false } s) { s.LostPointer(); Draw(); } };
        // The bar's buttons mark their own events as handled; the pointer they let go of is looked at all the same.
        _page.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => LetGo()), true);
        // A pressed button of the bar lets go of the pointer it held, which XAML tells as the pointer leaving the page: the
        // ring and the size went although it never left the screen. Only a pointer that is somewhere else has left.
        _page.PointerExited += (_, _) => { if (!OverScreen()) Leave(); else LetGo(); };
        _page.KeyDown += Key;
        _hud.ModePressed += m => _host.Pressed(this, m);
        _hud.RecordPressed += _host.PressedRecord;
        _hud.ClosePressed += () => _host.Cancelled("the close button");
        _hud.OnIsland += Leave;

        void Dwm(int attr, int v) => Win32.DwmSetWindowAttribute(Hwnd, attr, ref v, 4);
    }

    ViewSize View => new(Rect.W / Scale, Rect.H / Scale);

    // ---- a capture ----

    /// Puts the window, cloaked, on its monitor and starts a pick on it. The picture comes later (Paint).
    public void Begin(ShotFrame f, ShotMonitor m, ShotHudState hud, (int X, int Y) pointer)
    {
        Monitor = m; Problem = null; Ready = false; Up = false; _here = m.Rect.Holds(pointer.X, pointer.Y); _rightDown = false;
        ShowCloaked(m.Rect);
        Pick = new RegionSelector(m.Rect, View, f.Windows, Shot.Pick(hud.Mode), pointer);
        _hud.Fail(null, View.H);
        Fit();
        Hud(hud);
    }

    /// On its monitor and composed, but cloaked: nothing of it can be seen or clicked.
    public void ShowCloaked(PxRect at)
    {
        WindowKinds.Cloak(Hwnd, true);
        ShotNative.Place(Hwnd, at, show: false);
        if (!_firstShown) { _firstShown = true; _win.AppWindow.Show(false); }   // the first show is what makes WinUI lay the page out
        ShotNative.Place(Hwnd, at, show: true);
        WindowKinds.StripFrame(Hwnd);
        Rect = at;
        Scale = ShotNative.ScaleOf(Hwnd);
    }

    /// The frozen picture, pixel for pixel.
    public void Paint(ShotPicture pic)
    {
        WriteableBitmap? bmp = null;
        if (_kept?.TryGetTarget(out bmp) != true || bmp!.PixelWidth != pic.W || bmp.PixelHeight != pic.H)
            _kept = new WeakReference<WriteableBitmap>(bmp = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("screenshot", new WriteableBitmap(pic.W, pic.H)));
        pic.Into(bmp);
        _picture.Source = bmp;
    }

    /// No picture of this monitor: the panel says why, and only Esc works here.
    public void Fail(string why)
    {
        Problem = why;
        _picture.Source = null;
        _hud.Fail(why, View.H);
        _region.Clear();
        _page.Cursor(InputSystemCursorShape.Arrow);
    }

    /// On screen, on top of everything, without taking the keyboard.
    public bool Raise()
    {
        bool at = ShotNative.Place(Hwnd, Monitor!.Rect, show: true);
        WindowKinds.Cloak(Hwnd, false);
        Up = true;
        return at;
    }

    /// The keyboard to this page; raise: and the foreground, which a --test run never takes.
    public void TakeKeyboard(bool raise)
    {
        if (raise) _ = Focus.Raise(Hwnd);
        _page.Focus(FocusState.Programmatic);
    }

    /// Off the screen at once (cloaked first, so Windows plays no animation), its picture dropped.
    public void Park(bool keepCloaked)
    {
        WindowKinds.Cloak(Hwnd, true);
        if (!keepCloaked) Win32.ShowWindow(Hwnd, ShotNative.SwHide);
        Up = false; Ready = false; Pick = null; Monitor = null; Problem = null; _here = false;
        _page.ReleasePointerCaptures();
        _picture.Source = null;
        if (_kept?.TryGetTarget(out var bmp) == true) ShotPicture.Wipe(bmp);
        _region.Clear();
        _hud.Quiet(false);
        _hud.Down();
    }

    /// The size or the scale changed under the page (a DPI change is told after the window has moved).
    void Fit()
    {
        if (Rect.W <= 0) return;
        Scale = ShotNative.ScaleOf(Hwnd);
        var v = View;
        _picture.Width = v.W; _picture.Height = v.H;
        _region.Fit(Rect, Scale);
        _hud.Fit(v.W);
        Pick?.Resize(v);
        if (Problem != null) _hud.Fail(Problem, v.H);
        if (Monitor != null) Draw();
    }

    // ---- drawing ----

    public void Hud(ShotHudState s)
    {
        bool rec = _shown?.Record != s.Record;
        _shown = s;
        _hud.Show(s);
        if (rec) _region.Record(s.Record);
        if (Problem == null) _page.Cursor(s.Mode is Shot.Rect or Shot.Text ? InputSystemCursorShape.Cross : InputSystemCursorShape.Arrow);
    }

    public void SetMode(PickMode m) { Pick?.SetMode(m); Draw(); }

    /// A refused capture: a new pick in the same place, so the person can try again.
    public void Again(ShotFrame f, PickMode mode)
    {
        if (Monitor == null) return;
        Pick = new RegionSelector(Monitor.Rect, View, f.Windows, mode, ShotNative.Cursor());
        Draw();
    }

    public void Draw()
    {
        if (Pick is not { } s || Problem != null) { _region.Clear(); return; }
        var v = s.View;
        // With several screens only the one the pointer (or the keyboard pick) is on shows a pick.
        bool mine = _here || s.ByKeys || s.Selecting || s.Done;
        _region.Draw(mine ? v : null, mine ? v.Selection : null);
        _hud.Quiet(v.Selecting);
    }

    /// Where the pointer is as the overlay comes up: it went on moving while the picture was taken, and a window that
    /// comes up under a pointer at rest is told nothing.
    public void Point(int x, int y)
    {
        if (Pick is not { Done: false, Selecting: false, ByKeys: false } s || Monitor is not { } m) return;
        _here = m.Rect.Holds(x, y);
        if (_here) { var r = RegionGeometry.ToView(new PxRect(x, y, 0, 0), m.Rect, View); s.Move(new ViewPoint(r.X, r.Y)); }
        Draw();
    }

    bool OverScreen() => ShotNative.Cursor() is { } c && Monitor is { } m && m.Rect.Holds(c.X, c.Y);

    /// A pointer held by a button of the bar was let go of over the page: nothing tells the page so until it moves again,
    /// and until then neither the ring nor the size would be there.
    void LetGo()
    {
        if (_here || !Up || Problem != null || ShotNative.Cursor() is not { } c || Monitor is not { } m || !m.Rect.Holds(c.X, c.Y)) return;
        var at = RegionGeometry.ToView(new PxRect(c.X, c.Y, 0, 0), m.Rect, View);
        if (!_hud.OnBar(_page, at.X, at.Y)) Point(c.X, c.Y);
    }

    /// The pointer is on another screen now.
    public void Leave()
    {
        if (!_here && Pick?.ByKeys != true) return;
        if (Pick is { Selecting: true }) return;
        _here = false;
        Draw();
    }

    public void Theme(bool dark)
    {
        _dark = dark;
        _ink.Theme(dark);
        _page.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _region.Theme(dark);
        _hud.Theme(dark);
        if (_shown != null) _hud.Show(_shown);
    }

    // ---- input ----

    ViewPoint At(PointerRoutedEventArgs e) { var p = e.GetCurrentPoint(_page).Position; return new ViewPoint(p.X, p.Y); }

    void Moved(PointerRoutedEventArgs e)
    {
        if (Pick is not { Done: false } s || Problem != null) return;
        var pt = e.GetCurrentPoint(_page).Properties;
        // Windows tells a second button of a mouse that already holds one down as a move, not as a press.
        if (pt.IsRightButtonPressed && !_rightDown) { _rightDown = true; Right(); return; }
        if (!pt.IsRightButtonPressed) _rightDown = false;
        if (pt.PointerUpdateKind == PointerUpdateKind.LeftButtonReleased) { Up1(e); return; }
        _here = true;
        s.Move(At(e));
        Draw();
    }

    void Pressed(PointerRoutedEventArgs e)
    {
        if (Pick is not { Done: false } s || Problem != null) return;
        e.Handled = true;
        var pt = e.GetCurrentPoint(_page).Properties;
        _here = true;
        if (pt.IsRightButtonPressed) { _rightDown = true; Right(); return; }
        if (pt.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed && !pt.IsLeftButtonPressed) return;
        _page.CapturePointer(e.Pointer);
        _page.Focus(FocusState.Programmatic);
        s.Press(At(e));
        Draw();
    }

    void Released(PointerRoutedEventArgs e)
    {
        var kind = e.GetCurrentPoint(_page).Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.RightButtonReleased) { _rightDown = false; return; }
        if (Pick is { Done: false } && Problem == null) Up1(e);
    }

    void Up1(PointerRoutedEventArgs e)
    {
        if (Pick is not { } s) return;
        var r = s.Release(At(e));
        _page.ReleasePointerCapture(e.Pointer);
        Draw();
        if (r != null) _host.Picked(this, r);
    }

    /// Right button: a drag is dropped and the overlay stays; with no drag it closes.
    void Right()
    {
        if (Pick is not { } s) return;
        if (s.RightPress()) { _page.ReleasePointerCaptures(); Draw(); }
        else _host.Cancelled("right-click");
    }

    static bool Down(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

    void Key(object sender, KeyRoutedEventArgs e)
    {
        if (Monitor == null) return;
        if (e.Key == VirtualKey.Escape) { e.Handled = true; if (!e.KeyStatus.WasKeyDown) _host.Cancelled("Esc"); return; }
        if (Problem != null || Pick is not { Done: false } s) return;
        if (Down(VirtualKey.Control) || Down(VirtualKey.Menu) || Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) return;
        bool shift = Down(VirtualKey.Shift), again = e.KeyStatus.WasKeyDown;
        string? mode = e.Key switch { VirtualKey.R => Shot.Rect, VirtualKey.W => Shot.Window, VirtualKey.F => Shot.Full, VirtualKey.T => Shot.Text, _ => null };
        if (mode != null) { e.Handled = true; if (!again) _host.Pressed(this, mode); return; }
        (int X, int Y)? step = e.Key switch { VirtualKey.Left => (-1, 0), VirtualKey.Right => (1, 0), VirtualKey.Up => (0, -1), VirtualKey.Down => (0, 1), _ => null };
        if (step is { } d)
        {
            e.Handled = true;
            _page.Focus(FocusState.Programmatic);                       // from a button back to the pick, so Enter takes it
            s.Nudge(d.X, d.Y, shift);
            Draw();
            return;
        }
        if (e.Key == VirtualKey.V) { e.Handled = true; if (!again) _host.PressedRecord(); return; }
        if (e.Key is VirtualKey.Enter or VirtualKey.Space)
        {
            // On a focused button these are the button's: Space is on its way to it, and Enter the page hands over.
            if (again) return;
            if (FocusManager.GetFocusedElement(_page.XamlRoot) is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase b)
            {
                if (e.Key == VirtualKey.Enter) { e.Handled = true; _hud.Enter(b); }
                return;
            }
            e.Handled = true;
            var r = s.Confirm();
            Draw();
            if (r != null) _host.Picked(this, r);
        }
    }

    /// Windows still has it.
    public bool There => ShotNative.RectOf(Hwnd) != null;

    public void Close()
    {
        _closing = true;
        bool there = WindowFrame.Close(_win);
        _region.Release(); _hud.Release();
        if (!there) _log("a capture overlay was gone already");
    }
}
