using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Features.Wallpapers;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Wallpapers.Window;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Mantle.Core.Platform;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Mantle.App.Surfaces.WallpapersIsland;

/// <summary>
/// The Wallpapers window: his library, the built-in photos, what a wallpaper lets him change, and what the desktop does now.
/// An ISLAND WINDOW like Files, the task manager and Settings: a real top-level window on the bar's list and in Alt+Tab, no
/// system title bar, resizable, its place remembered.
/// <list type="bullet">
/// <item>This file: the window itself and its <see cref="WallpapersWindow"/> (every word and every rule is there).</item>
/// <item>.Frame.cs: the header, the tabs and chips, the news strip, where each part goes at each width.</item>
/// <item>.Grid.cs and .Pictures.cs: the cards, made only for what is on the screen, and their pictures.</item>
/// <item>.Details.cs and .Editor.cs: the side about one wallpaper and its controls.</item>
/// <item>.Acts.cs: Windows' file box, dropped files, the menu, a photo's page.</item>
/// </list>
/// Closing destroys the window, its model and every picture. In --test it follows TestQuiet: never activated, unless
/// the PC shows its tests; then it takes the keyboard as it does for him.
/// </summary>
[Mantle.App.Shell.Surface(WallpaperWindowCommands.Surface)]
internal sealed partial class WallpapersSurface : Mantle.App.Shell.ISurface, Mantle.App.Shell.ISurfaceSaysGone
{
    public const double Radius = 8, WDip = WallpapersWindow.Width, HDip = WallpapersWindow.Height, MinW = WallpapersWindow.MinWidth, MinH = WallpapersWindow.MinHeight, Air = 12, HeaderDip = 56;
    public const string Aumid = "Mantle.Wallpapers";

    /// The window's commands: the App sets it once, and the open window lends them its buttons.
    public static WallpaperWindowCommands? Commands;
    /// Called with the reason when the window could not be made: the App sets it once and tells the person, since there is no window to say it in.
    public static Action<string>? DidNotOpen;
    static JsonElement? _place;                                            // the saved place, read once (UI thread)

    /// Never activated, invisible and click-through: a test nobody watches. A test the PC shows takes the keyboard.
    static bool Quiet => Mantle.App.Host.Quiet;

    Action? _saysGone;
    Action? Mantle.App.Shell.ISurfaceSaysGone.Gone { get => _saysGone; set => _saysGone = value; }

    volatile bool _shown, _minimized;
    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub;
    TaskUi _ui = null!;
    WallpapersWindow? _model;
    WallpaperHost? _host;
    Window? _win;
    IntPtr _hwnd;
    Grid _root = null!, _panelGrid = null!;
    Border _panel = null!;
    LevitatePanel? _lev;
    bool _dark, _closing, _ownMax, _fixing, _opening, _stale;
    RectInt32 _beforeMax;
    double _scale = 1;
    DispatcherQueueTimer? _placeT;

    public bool Shown => _shown;

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _themeSub = ctx.On<Mantle.Core.Look.ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark && _win != null) return;
            _dark = d;
            if (_win != null) ApplyTheme();
        });
    }

    // ---- open and close: made each time ----

    public void Show(string why) => Open(why);
    public void Hide(string why) => CloseNow(why);

    async void Open(string via)
    {
        if (_opening) return;
        string step = "again";
        try
        {
            if (_win != null && !_closing)
            {
                if (_win.AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized) op.Restore();
                if (!Quiet) { Win32.ShowWindow(_hwnd, Win32.SW_SHOW); Raise(); }
                _ctx.Log.Line("brought to the front (" + via + ")");
                return;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (_place == null)
            {
                step = "the saved place";
                _opening = true;
                var r = await _ctx.CallAsync("wallpaper.place");
                _opening = false;
                if (_ctx == null || _gone) return;
                if (!r.Ok) _ctx.Log.Line("the saved place could not be read (" + r.Error + "); centred instead");
                _place = r.Ok && r.Result.ValueKind == JsonValueKind.Object ? r.Result.Clone() : default(JsonElement);
            }
            step = "Make";
            Make();
            step = "PlaceWindow";
            PlaceWindow(_place.Value);
            step = "Draw";
            _shown = true;
            _closing = false;
            Join();
            if (Commands is { } c) c.Buttons = act => _ctx.Dispatcher.TryEnqueue(() => Button(act));
            step = "Show";
            WindowFrame.Off(_hwnd);                                         // no bare frame before the island is there
            if (Quiet) _win!.AppWindow.Show(false);
            else { _win!.Activate(); Raise(); }
            Play(true, WindowFrame.BackAfter(_hwnd));
            _ctx.Log.Line($"shown ({via}) in {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception x) when (x is not OutOfMemoryException)       // async void: whatever gets past here takes the whole of Mantle down
        {
            _opening = false;
            _ctx.Log.Line($"did not open at {step}: {PlatformWords.Kind(x)}");
            if (step != "again") LetGo();
            _saysGone?.Invoke();
            DidNotOpen?.Invoke(PlatformWords.Why(x));
        }
    }

    // ---- the model: made with the window, gone with it ----

    /// The library is there, or the window says why it is not and waits for it.
    void Join()
    {
        Unjoin();
        _host = WallpaperHost.Now;
        WallpaperHost.Made += JoinSoon;
        if (_host != null) _host.Owner.Changed += JoinSoon;
        TryJoin();
    }

    void JoinSoon() => _ctx.Dispatcher.TryEnqueue(() =>
    {
        if (!_shown || _model != null) return;
        if (!ReferenceEquals(_host, WallpaperHost.Now)) Join(); else TryJoin();
    });

    void TryJoin()
    {
        if (_model != null) return;
        if (_host?.Owner.Walls is not { } walls)
        {
            Nothing(_host?.Owner.Reason is { Length: > 0 } why ? why : "Mantle is still starting");
            return;
        }
        var root = _root;
        var m = new WallpapersWindow(new LibraryShelf(walls, _ctx.Test), WallpaperLanes.Real(
            a => _ctx.Dispatcher.TryEnqueue(() => a()), Later, _ctx.Log.Line));
        _model = m;
        m.Changed += Redraw;
        m.KeyboardTo += KeyboardTo;
        m.ScrollTo += id => ScrollToCard(id);
        m.OpenPage += Browse;
        m.CloseAsked += () => CloseNow("Esc");
        m.ThumbWanted += job => _ = FrameAsync(job, m);
        Redraw();
        if (Quiet) return;
        _ctx.Dispatcher.TryEnqueue(() => { if (ReferenceEquals(root, _root) && _shown) KeyboardTo(new WallpaperGoTo(null, _model?.View ?? WallpaperView.Library)); });
    }

    void Unjoin()
    {
        WallpaperHost.Made -= JoinSoon;
        if (_host != null) _host.Owner.Changed -= JoinSoon;
        _host = null;
        var m = _model;
        _model = null;
        m?.Dispose();
    }

    void Later(TimeSpan after, Action act)
    {
        var t = _ctx.Dispatcher.CreateTimer();
        t.Interval = after > TimeSpan.Zero ? after : TimeSpan.FromMilliseconds(1);
        t.IsRepeating = false;
        t.Tick += (x, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            x.Stop();
            act();
        };
        t.Start();
    }

    /// Minimised, nothing is drawn: once when it comes back.
    void Redraw()
    {
        if (!_shown || _model is not { } m) return;
        if (_minimized) { _stale = true; return; }
        _stale = false;
        Draw(m);
    }

    void Button(string act)
    {
        if (!_shown) return;
        if (act == "close") CloseNow("asked");
        else if (act == "minimize") MinimizeWindow();
        else ToggleMax();
    }

    void MinimizeWindow() { if (_win?.AppWindow.Presenter is OverlappedPresenter p) p.Minimize(!Quiet); }
    void ToggleMax() { if (_win?.AppWindow.Presenter is OverlappedPresenter p) p.Maximize(); }   // OnChanged turns it into the work area less 12, or back

    /// The keyboard goes to the window; when Windows says no, the log says what to do about it.
    void Raise()
    {
        string how = Mantle.App.Native.Focus.Raise(_hwnd);
        if (!how.StartsWith("focused", StringComparison.Ordinal)) _ctx.Log.Line("no keyboard focus (" + how + "); click in it to type");
    }

    /// A window that failed while it was made is let go, so the next open really makes a new one.
    void LetGo()
    {
        var win = _win;
        _closing = true;
        _shown = false;
        WindowFrame.Close(win);
        Forget();
        _closing = false;
    }

    void Forget()
    {
        Unjoin();
        if (Commands is { } c) c.Buttons = null;
        _lev?.Release(); _lev = null;
        _win = null; _hwnd = IntPtr.Zero; _minimized = false; _ownMax = false;
        ForgetFrame();
        WindowTies.Empty(_root, _panel, _panelGrid, _body, _left, _views, _over, _foot, _adds, _news, _newsLines, _newsPlate, _warnings, _empty, _chips, _canvas, _scroll,
            _side, _preview, _previewPhoto, _deeds, _livelyDeeds, _card, _stateBad, _notes, _pageNotes, _editor, _pauseBody, _pauseNotes, _rules, _livelyBody);
    }

    void Make()
    {
        ForgetFrame();                                                      // opened again while the last window still sinks out: nothing of it is kept
        _ownMax = false; _minimized = false; _stale = false;
        Build();
        _win = new Window { Title = WallpapersWindow.WindowTitle, Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = true; p.IsMaximizable = true; p.IsMinimizable = true;
        p.SetBorderAndTitleBar(true, false);                                // the system's resize grips, no title bar
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = !_ctx.Test;
        _win.SystemBackdrop = new TransparentBackdrop();
        var ties = new WindowTies(_win, "wallpapers");
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        int round = Win32.DWMWCP_ROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        if (_ctx.Test) ex |= Win32.WS_EX_TOOLWINDOW;
        if (Quiet) ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        Identity();
        _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;
        var win = _win;
        ties.Changed(OnChanged);
        ties.Closing((_, a) =>
        {
            if (_closing || !ReferenceEquals(win, _win)) return;
            a.Cancel = true;
            CloseNow("closed");
        });
        var root = _root;
        root.SizeChanged += (_, _) => { if (!ReferenceEquals(root, _root)) return; Sized(); LevPlace(); PlaceOver(); };
        ties.Screen(root, (_, _) =>                                         // on another screen, or Windows' scale changed
        {
            if (_closing || !ReferenceEquals(root, _root) || root.XamlRoot is not { } now || Math.Abs(_scale - now.RasterizationScale) < .001) return;
            _scale = now.RasterizationScale;
            DragRegions(); LevPlace();
        });
        ApplyTheme();
        _ctx.Log.Line("made the window (" + (!_ctx.Test ? "live" : Quiet ? "test: never activated, alpha 0, click-through" : "test, visible: takes the keyboard") + ")");
    }

    /// <summary>The theme pass: every brush this window owns takes its token's colour in place; nothing is made again.</summary>
    void ApplyTheme()
    {
        WindowFrame.Theme(_hwnd, _dark, _ctx.Log.Line);
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _ui.Theme(_dark);
        _lev?.Theme(_dark);
        ThemeOver();
        if (_ctx.Test) _ctx.Log.Line($"theme {(_dark ? "dark" : "light")}: title ink {OwnedInk.Hex(_ui.B("LvBarInk").Color)}, field {OwnedInk.Hex(_ui.B("LvBarFillOn").Color)}");
    }

    void Build()
    {
        var r = new CornerRadius(Radius);
        _ui = new TaskUi(_dark, _ctx.Log.Line);
        _lev = new LevitatePanel("wallpapers", r);
        _panelGrid = new LauncherGrid(AutomationControlType.Window) { CornerRadius = r, Background = new SolidColorBrush(default) };
        TaskUi.Named(_panelGrid, WallpapersWindow.Title, "walls.island");
        foreach (var layer in _lev.Layers) _panelGrid.Children.Add(layer);
        _panelGrid.Children.Add(Body());
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        _panel = new Border { CornerRadius = r, Child = _panelGrid };
        _root = new Grid { Background = new SolidColorBrush(default) };
        _root.Children.Add(_panel);
        _root.PreviewKeyDown += OnKey;
        TakeDrops(_root);
    }

    // ---- the window's own icon and taskbar identity (as FilesWindow.Identity) ----

    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, in Guid iid, out IntPtr store);
    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Set; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PropValue { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Text; }

    unsafe void Identity()
    {
        string icon = System.IO.Path.Combine(AppContext.BaseDirectory, "icons", "mantle-wallpapers.ico");
        if (!System.IO.File.Exists(icon)) _ctx.Log.Line("the window has no icon of its own: icons\\mantle-wallpapers.ico is missing beside the app");
        else
            try { _win!.AppWindow.SetIcon(icon); }
            catch (Exception e) { _ctx.Log.Line($"the window's icon was not set ({e.GetType().Name})"); }
        int hr = SHGetPropertyStoreForWindow(_hwnd, new Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), out IntPtr store);
        if (hr >= 0 && store != IntPtr.Zero)
        {
            var key = new PropKey { Set = new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), Id = 5 };   // PKEY_AppUserModel_ID
            var value = new PropValue { Type = 31, Text = Marshal.StringToCoTaskMemUni(Aumid) };
            var v = *(IntPtr**)store;
            hr = ((delegate* unmanaged<IntPtr, PropKey*, PropValue*, int>)v[6])(store, &key, &value);
            if (hr >= 0) hr = ((delegate* unmanaged<IntPtr, int>)v[7])(store);
            Marshal.FreeCoTaskMem(value.Text);
            ((delegate* unmanaged<IntPtr, uint>)v[2])(store);
        }
        if (hr < 0) _ctx.Log.Line($"the window's taskbar identity was not set (0x{hr:X8})");
    }

    /// The saved place if it still is on a screen, else 1100 x 720 centred on the work area with the pointer.
    void PlaceWindow(JsonElement saved)
    {
        double s = _scale;
        Mantle.App.Surfaces.Bar.Frame.FrameNative.GetCursorPos(out var pt);
        var work = (DisplayArea.GetFromPoint(new PointInt32(pt.X, pt.Y), DisplayAreaFallback.Nearest) ?? DisplayArea.Primary).WorkArea;
        var r = Centred(work, s);
        if (Num(saved, "x") is double x && Num(saved, "y") is double y && Num(saved, "w") is double w && Num(saved, "h") is double h)
        {
            var was = new RectInt32((int)Math.Round(x * s), (int)Math.Round(y * s), (int)Math.Round(Math.Max(MinW, w) * s), (int)Math.Round(Math.Max(MinH, h) * s));
            if (DisplayArea.GetFromRect(was, DisplayAreaFallback.None) != null) r = was;
            else _ctx.Log.Line("the saved place is on no display now; centred instead");
        }
        _win!.AppWindow.MoveAndResize(r);
    }

    static double? Num(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    static RectInt32 Centred(RectInt32 work, double s)
    {
        int w = (int)Math.Round(Math.Min(WDip * s, work.Width - 2 * Air * s)), h = (int)Math.Round(Math.Min(HDip * s, work.Height - 2 * Air * s));
        return new RectInt32(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h);
    }

    /// <summary>Size, place and state changes: the minimum size held, "maximised" = the work area less 12 (never edge to
    /// edge), the place saved 500 ms after the last move, and nothing drawn while it is minimised.</summary>
    void OnChanged(AppWindow w, AppWindowChangedEventArgs e)
    {
        if (_fixing) return;
        if (e.DidPresenterChange || e.DidSizeChange || e.DidPositionChange)
        {
            if (w.Presenter is OverlappedPresenter p)
            {
                bool min = p.State == OverlappedPresenterState.Minimized;
                if (min != _minimized) { _minimized = min; if (!min && _stale) Redraw(); }
                if (p.State == OverlappedPresenterState.Maximized)
                {
                    _fixing = true;
                    try
                    {
                        p.Restore();
                        if (_ownMax) { w.MoveAndResize(_beforeMax); _ownMax = false; }
                        else
                        {
                            _beforeMax = new RectInt32(w.Position.X, w.Position.Y, w.Size.Width, w.Size.Height);
                            var work = (DisplayArea.GetFromWindowId(w.Id, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary).WorkArea;
                            int a = (int)Math.Round(Air * _scale);
                            w.MoveAndResize(new RectInt32(work.X + a, work.Y + a, work.Width - 2 * a, work.Height - 2 * a));
                            _ownMax = true;
                        }
                    }
                    finally { _fixing = false; }
                    DrawMax();
                    LevPlace();
                    return;
                }
            }
            int mw = (int)Math.Round(MinW * _scale), mh = (int)Math.Round(MinH * _scale);
            if (e.DidSizeChange && (w.Size.Width < mw || w.Size.Height < mh))
            {
                _fixing = true;
                try { w.Resize(new SizeInt32(Math.Max(mw, w.Size.Width), Math.Max(mh, w.Size.Height))); } finally { _fixing = false; }
            }
            if (!_minimized && (e.DidSizeChange || e.DidPositionChange)) { SavePlaceSoon(); LevPlace(); }
        }
    }

    void SavePlaceSoon()
    {
        _placeT ??= _ctx.Dispatcher.CreateTimer();
        _placeT.Interval = TimeSpan.FromMilliseconds(500);
        _placeT.IsRepeating = false;
        _placeT.Tick -= OnPlaceTick; _placeT.Tick += OnPlaceTick;
        _placeT.Stop(); _placeT.Start();
    }

    void OnPlaceTick(DispatcherQueueTimer t, object o)
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        t.Stop();
        if (_win == null || _ownMax) return;                                // a "maximised" size is not the one to remember
        var a = _win.AppWindow;
        double s = _scale;
        var at = new JsonObject
        {
            ["x"] = Math.Round(a.Position.X / s), ["y"] = Math.Round(a.Position.Y / s), ["w"] = Math.Round(a.Size.Width / s), ["h"] = Math.Round(a.Size.Height / s),
        };
        using (var doc = JsonDocument.Parse(at.ToJsonString())) _place = doc.RootElement.Clone();
        _ = _ctx.CallAsync("wallpaper.place", at);
    }

    /// <summary>The header is the drag area, except its buttons.</summary>
    void DragRegions()
    {
        if (_win == null || _closing) return;
        try
        {
            double w = _root.ActualWidth, to = w - 8 - 3 * 34;
            if (_adds is { ActualWidth: > 0 }) to = _adds.TransformToVisual(_root).TransformPoint(default).X;
            var strips = _over.Visibility == Visibility.Visible ? Array.Empty<RectInt32>()
                : new[] { new RectInt32(0, 0, (int)Math.Round(Math.Max(0, to - 8) * _scale), (int)Math.Round(HeaderDip * _scale)) };
            InputNonClientPointerSource.GetForWindowId(_win.AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption, strips);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            _ctx.Log.Line("the header could not be made the drag area (" + e.GetType().Name + "); the window moves only by keyboard (Alt+Space)");
        }
    }

    void LevPlace()
    {
        if (_lev != null) PlaceLev(_lev, _root);
    }

    void PlaceLev(LevitatePanel lev, FrameworkElement at)
    {
        if (_win == null || at.ActualWidth <= 0) return;
        var a = _win.AppWindow;
        var area = DisplayArea.GetFromWindowId(a.Id, DisplayAreaFallback.Nearest);
        if (area == null) return;
        double s = _scale;
        var o = area.OuterBounds;
        var p = ReferenceEquals(at, _root) ? default : at.TransformToVisual(_root).TransformPoint(default);
        lev.Place(o.Width / s, o.Height / s, (a.Position.X - o.X) / s + p.X, (a.Position.Y - o.Y) / s + p.Y, at.ActualWidth, at.ActualHeight, _dark);
    }

    /// LiftIn on open, SinkOut on close; reduced motion: a 120 ms fade only.
    void Play(bool inward, Action? done)
    {
        Track[] tracks = LevitateMotion.Reduced()
            ? new[] { new Track("opacity", inward ? 0 : 1, inward ? 1 : 0, 120, 0, LevitateTokens.Ease) }
            : inward ? Motion.LiftIn : Motion.SinkOut;
        LevitateMotion.Play(_panel, tracks, done, 0.5, 0.5);
    }

    /// Close (its button, Esc, Alt+F4, the bar): the model stops, the window sinks out, then it and its pictures are gone.
    void CloseNow(string why)
    {
        if (_win == null || _closing) return;
        if (_placeT is { IsRunning: true } t) OnPlaceTick(t, t);             // moved a moment ago: that place counts too
        _closing = true;
        _shown = false;
        _ctx.Log.Line("closing (" + why + ")");
        Unjoin();
        if (Commands is { } c) c.Buttons = null;
        var win = _win;
        var lev = _lev;
        WindowFrame.Off(_hwnd);                                             // nothing but the island sinks out
        Play(false, () =>
        {
            WindowFrame.Close(win);                                         // off the screen first, then taken down
            if (!ReferenceEquals(_win, win)) { lev?.Release(); return; }   // it was opened again meanwhile
            Forget();
            _closing = false;
            _ctx.Log.Line("destroyed");
            _saysGone?.Invoke();
        });
    }

    bool _gone;

    public void Destroy(string why)
    {
        _gone = true;
        _themeSub?.Dispose();
        _placeT?.Stop();
        _closing = true;
        _shown = false;
        WindowFrame.Close(_win);
        if (_win != null) Forget();
        _ctx?.Log.Line("destroyed (" + why + ")");
    }
}
