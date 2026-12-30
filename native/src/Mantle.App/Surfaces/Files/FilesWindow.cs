using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.Core.Commands;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Mantle.App.Surfaces.Files;

/// <summary>
/// One Files window: an ISLAND WINDOW like the task manager's (Surfaces/TaskManagerWindow): a real top-level window, no
/// system title bar, its client area one island (radius 8, the Levitate layers) on a clear backdrop, resizable from its
/// edges, "maximised" = the work area less 12, its place remembered (files.place).
/// This file is the window itself; .Data.cs its tabs and its talk with Core; .Chrome.cs everything round the list;
/// .List.cs the list. Close destroys it. In --test it follows TestQuiet: quiet = never activated, alpha 0, click-through.
/// </summary>
internal sealed partial class FilesWindow
{
    public const double Radius = 8, WDip = 1080, HDip = 700, MinW = 560, MinH = 380, Air = 12, CascadeDip = 28;

    readonly Mantle.App.Shell.ISurfaceContext _ctx;
    readonly Action<FilesWindow> _gone;
    Window? _win;
    IntPtr _hwnd;
    Grid _root = null!, _panelGrid = null!;
    Border _panel = null!;
    LevitatePanel? _lev;
    OwnedInk _ink = null!;
    bool _dark, _closing, _ownMax, _fixing, _minimized, _focused;
    RectInt32 _beforeMax;
    double _scale = 1;
    readonly List<DispatcherQueueTimer> _timers = new();
    DispatcherQueueTimer? _placeT;

    public string Id { get; private set; }

    /// Made ahead and hidden (FilesSurface.Keep.cs): no tab, no folder, no question to Core, no timer, until it is opened.
    bool _spare, _spareLoaded;

    public FilesWindow(string id, Mantle.App.Shell.ISurfaceContext ctx, bool dark, Action<FilesWindow> gone)
    {
        Id = id; _ctx = ctx; _dark = dark; _gone = gone;
    }

    void Log(string line) => _ctx.Log.Line(Id + ": " + line);

    /// <summary>Makes, places and shows the window, the kept first view already in it, and tells Core how it went.</summary>
    public bool Open(JsonElement e)
    {
        string step = "Make";
        bool warm = _win != null;
        try
        {
            if (_win == null)
            {
                Build();                                                    // FilesWindow.Chrome.cs
                Make();
            }
            step = "Start";
            Start(e);                                                       // FilesWindow.Data.cs: the first tab, its cache
            step = "Place";
            Place(e);
            step = "Show";
            WindowFrame.Off(_hwnd);                                         // no bare frame before the island is there
            if (Quiet) _win!.AppWindow.Show(false); else _win!.Activate();
            Play(true, WindowFrame.BackAfter(_hwnd));
            Log("shown (" + (Str(e, "via") ?? "open") + ")");
            TellShown(true, null, warm);
            _ = BootSafely();
            if (_spareLoaded) { _spareLoaded = false; DragRegions(); LevPlace(); SideLayout(); Drawn(); }
            return true;
        }
        catch (Exception x) when (x is not OutOfMemoryException)            // whatever it was: no blank window stays, and Core hears of it
        {
            string why = $"at {step}: {Mantle.Core.Platform.PlatformWords.Kind(x)}";
            Log("did not open " + why + (_ctx.Test ? " " + x.StackTrace : ""));
            Drop("it failed " + why);
            TellShown(false, why);
            return false;
        }
    }

    /// <summary>All of a window that does not depend on what it will show, made and left hidden. It throws when it cannot.</summary>
    public void MakeAhead()
    {
        _spare = true;
        Build();
        Make();
    }

    /// <summary>The hidden window becomes the one Core knows as <paramref name="id"/>; <see cref="Open"/> does the rest.</summary>
    public void Take(string id)
    {
        Id = id;
        _spare = false;
        _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;          // the display's scale may have changed while it waited
    }

    static bool Quiet => Mantle.App.Host.Quiet;

    public void TellShown(bool ok, string? error, bool warm = false) =>
        _ = Call("shown", new JsonObject { ["ok"] = ok, ["error"] = error, ["warm"] = warm, ["hwnd"] = _hwnd.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) });

    /// <summary>One Core command of this window ("files." + name, its win added). Never throws: a failure is a result with its reason.</summary>
    async Task<CommandResult> Call(string name, JsonObject? args = null)
    {
        args ??= new JsonObject();
        args["win"] = Id;
        try { return await _ctx.CallAsync("files." + name, args); }
        catch (Exception x) when (x is InvalidOperationException or ArgumentException or OperationCanceledException or TimeoutException or JsonException)
        {
            Log($"files.{name} threw {Mantle.Core.Platform.PlatformWords.Kind(x)}");
            return CommandResult.Fail("Mantle's Files service did not answer. Try again.");
        }
    }

    void Make()
    {
        _win = new Window { Title = "Mantle Files", Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = true; p.IsMaximizable = true; p.IsMinimizable = true;
        p.SetBorderAndTitleBar(true, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = !_ctx.Test;
        _win.SystemBackdrop = new TransparentBackdrop();
        var ties = new WindowTies(_win, "files");
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        int round = Win32.DWMWCP_ROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        if (_ctx.Test) ex |= Win32.WS_EX_TOOLWINDOW;
        if (Quiet) ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        WindowFrame.Theme(_hwnd, _dark, Log);
        _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;
        Identity();                                                         // FilesWindow.Drag.cs
        ties.Activated((_, a) =>
        {
            bool on = a.WindowActivationState != WindowActivationState.Deactivated;
            _focused = on;
            if (on) KeepFocus(); else CloseMenus();                         // a menu goes when another window comes, like Windows' own
            if (_keyFocus && !_closing && _tabs.Count > 0) ListRender();      // the ring shows only where keys go
        });
        ties.Changed(OnChanged);
        ties.Screen(_root, (_, _) => { if (_closing || _spare || _root.XamlRoot == null || Math.Abs(_scale - _root.XamlRoot.RasterizationScale) < .001) return; _scale = _root.XamlRoot.RasterizationScale; DragRegions(); LevPlace(); _forceFill = true; Render(); });
        ties.Closing((_, a) =>
        {
            if (_closing) return;
            a.Cancel = true;
            if (_spare) return;
            CloseNow("closed", told: false);
        });
        _root.SizeChanged += (_, _) => { if (_spare) return; DragRegions(); LevPlace(); SideLayout(); };
        _root.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => KeepFocus()), true);
        _list.Loaded += (_, _) => { if (_spare) _spareLoaded = true; else Drawn(); };
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(_dark);
    }

    void Drawn()
    {
        FocusListSoon();
        _ctx.Dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => { if (!_closing) _ = Call("painted"); });      // after the first layout; Core counts only the first
    }

    /// <summary>The remembered place while it is on a display, else centred on the work area with the pointer; each further
    /// window a step down and right.</summary>
    void Place(JsonElement e)
    {
        double s = _scale;
        Mantle.App.Surfaces.Bar.Frame.FrameNative.GetCursorPos(out var pt);
        var area = DisplayArea.GetFromPoint(new PointInt32(pt.X, pt.Y), DisplayAreaFallback.Nearest) ?? DisplayArea.Primary;
        RectInt32? r = null;
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("bounds", out var b) && Num(b, "x") is { } x && Num(b, "y") is { } y && Num(b, "width") is { } w && Num(b, "height") is { } h)
        {
            var saved = new RectInt32(Px(x), Px(y), Px(Math.Max(MinW, w)), Px(Math.Max(MinH, h)));
            if (DisplayArea.GetFromRect(saved, DisplayAreaFallback.None) is { } on) { r = saved; area = on; }
            else Log("the saved place is on no display now; centred instead");
        }
        var work = area.WorkArea;
        if (r is not { } at)
        {
            int cw = (int)Math.Round(Math.Min(WDip * s, work.Width - 2 * Air * s)), ch = (int)Math.Round(Math.Min(HDip * s, work.Height - 2 * Air * s));
            at = new RectInt32(work.X + (work.Width - cw) / 2, work.Y + (work.Height - ch) / 2, cw, ch);
        }
        int step = Px(CascadeDip * (int)(Num(e, "cascade") ?? 0));
        if (step > 0)
        {
            at.X = Math.Max(work.X, Math.Min(at.X + step, work.X + work.Width - at.Width));
            at.Y = Math.Max(work.Y, Math.Min(at.Y + step, work.Y + work.Height - at.Height));
        }
        _win!.AppWindow.MoveAndResize(at);
        int Px(double v) => (int)Math.Round(v * s);
    }

    void OnChanged(AppWindow w, AppWindowChangedEventArgs e)
    {
        if (_fixing || _closing || _spare) return;
        if (!e.DidPresenterChange && !e.DidSizeChange && !e.DidPositionChange) return;
        if (w.Presenter is OverlappedPresenter p)
        {
            _minimized = p.State == OverlappedPresenterState.Minimized;
            if (p.State == OverlappedPresenterState.Maximized) { ToggleMax(w, p); return; }
        }
        int mw = (int)Math.Round(MinW * _scale), mh = (int)Math.Round(MinH * _scale);
        if (!_minimized && e.DidSizeChange && (w.Size.Width < mw || w.Size.Height < mh))
        {
            _fixing = true;
            try { w.Resize(new SizeInt32(Math.Max(mw, w.Size.Width), Math.Max(mh, w.Size.Height))); } finally { _fixing = false; }
        }
        if (!_minimized) { SavePlaceSoon(); LevPlace(); }
    }

    /// "Maximised" = the work area less 12 all round (never edge to edge); again = back to the size before.
    void ToggleMax(AppWindow w, OverlappedPresenter p)
    {
        _fixing = true;
        try
        {
            if (p.State == OverlappedPresenterState.Maximized) p.Restore();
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
        MaxLook(_ownMax);
        LevPlace();
    }

    public void WinOp(string? op)
    {
        if (_win?.AppWindow.Presenter is not OverlappedPresenter p) return;
        if (op == "min") p.Minimize();
        else if (op == "max") ToggleMax(_win.AppWindow, p);
    }

    public void Front()
    {
        if (_win == null || _closing) return;
        if (_win.AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized) op.Restore();
        if (!Quiet) { Win32.ShowWindow(_hwnd, Win32.SW_SHOW); Win32.SetForegroundWindow(_hwnd); }
        Log("brought to the front");
    }

    /// A one-shot timer, made once by its owner and stopped with the window.
    DispatcherQueueTimer Once(double ms, Action act)
    {
        var t = _ctx.Dispatcher.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = false;
        t.Tick += (x, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (_closing) return;
            x.Stop();
            act();
        };
        _timers.Add(t);
        return t;
    }
    static void Again(DispatcherQueueTimer t) { t.Stop(); t.Start(); }

    void SavePlaceSoon() => Again(_placeT ??= Once(500, () =>
    {
        if (_win == null || _ownMax || _minimized) return;                  // a "maximised" size is not the one to remember
        var a = _win.AppWindow;
        double s = _scale;
        _ = Call("place", new JsonObject
        {
            ["x"] = Math.Round(a.Position.X / s), ["y"] = Math.Round(a.Position.Y / s), ["w"] = Math.Round(a.Size.Width / s), ["h"] = Math.Round(a.Size.Height / s),
        });
    }));

    void LevPlace()
    {
        if (_win == null || _lev == null || _minimized || _root.ActualWidth <= 0) return;
        var a = _win.AppWindow;
        var o = (DisplayArea.GetFromWindowId(a.Id, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary).OuterBounds;
        double s = _scale;
        _lev.Place(o.Width / s, o.Height / s, (a.Position.X - o.X) / s, (a.Position.Y - o.Y) / s, _root.ActualWidth, _root.ActualHeight, _dark);
        LevCards();                                                         // FilesWindow.Cards.cs
    }

    /// The title area is the drag area, from the end of the tabs to the window's own buttons, and the strip above the tabs.
    void DragRegions()
    {
        if (_win == null) return;
        try
        {
            double w = _root.ActualWidth, from = DragFrom(), to = w - ControlsDip;
            var rects = new List<RectInt32> { R(0, 0, Math.Max(0, to), 6) };
            if (to > from) rects.Add(R(from, 0, to - from, HeaderDip));
            InputNonClientPointerSource.GetForWindowId(_win.AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption, rects.ToArray());
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            Log("the title area could not be made the drag area (" + e.GetType().Name + "); the window moves only by keyboard (Alt+Space)");
        }
        RectInt32 R(double x, double y, double w, double h) => new((int)Math.Round(x * _scale), (int)Math.Round(y * _scale), (int)Math.Round(w * _scale), (int)Math.Round(h * _scale));
    }

    void Play(bool inward, Action? done)
    {
        Track[] tracks = LevitateMotion.Reduced()
            ? new[] { new Track("opacity", inward ? 0 : 1, inward ? 1 : 0, 120, 0, LevitateTokens.Ease) }
            : inward ? Motion.LiftIn : Motion.SinkOut;
        LevitateMotion.Play(_panel, tracks, done, 0.5, 0.5);
    }

    public void CloseNow(string why, bool told)
    {
        if (_win == null || _closing) return;
        _closing = true;
        StopTimers();
        StopMedia();
        Log("closing (" + why + ")");
        if (!told) _ = Call("closed");
        _gone(this);
        WindowFrame.Off(_hwnd);                                             // nothing but the island sinks out
        Play(false, () => LetGo());
    }

    /// Without the motion: the app is ending, or the window failed while it was made.
    public void Drop(string why)
    {
        _closing = true;
        StopTimers();
        LetGo();
        Log("destroyed (" + why + ")");
    }

    void LetGo()
    {
        var win = _win;
        StopMedia();
        _win = null;
        WindowFrame.Close(win);                                             // off the screen first, then taken down (its floats are in it)
        _lev?.Release(); _lev = null;
        foreach (var f in _floats) f.Lev.Release();
        _floats.Clear();
        _ask?.Said.TrySetResult(null); _ask = null;                         // whoever waits for an answer gets Cancel
        _hwnd = IntPtr.Zero;
        ForgetRows();
    }

    void StopTimers() { foreach (var t in _timers) t.Stop(); }

    public void Theme(bool dark)
    {
        _dark = dark;
        if (_win == null || _closing) return;
        WindowFrame.Theme(_hwnd, dark, Log);
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(dark);
        foreach (var f in _floats) f.Lev.Theme(dark);
        _ink.Theme(dark);
    }

    internal static string? Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    internal static double? Num(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    internal static bool Flag(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
}
