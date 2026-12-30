using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Commands;
using Mantle.Core.Features.Settings;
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

namespace Mantle.App.Surfaces.SettingsIsland;

/// <summary>
/// The Mantle Settings window: what is Windows' own Settings elsewhere. An ISLAND WINDOW like Files and the task manager
/// (apps-r3/native/TASK-MANAGER.md, with the rows and controls of SETTINGS.md): a real top-level window on the bar's list and
/// in Alt+Tab, no system title bar, resizable, its place remembered. A click outside does not close it.
/// <list type="bullet">
/// <item>This file: the window itself, and what SettingsFeature calls (<see cref="Ask"/>, <see cref="Close"/>, <see cref="Pick"/>).</item>
/// <item>SettingsSurface.Frame.cs: the sidebar, the header, the page's frame and the found list.</item>
/// <item>SettingsSurface.Rows.cs: one control per row kind of the kit; Lists.cs and Pictures.cs: the long and the drawn ones.</item>
/// </list>
/// Every page is data (Mantle.Core/Features/Settings/Kit); nothing here knows a page by name. Close destroys the window
/// (with "Keep Mantle Settings ready" on it only hides it, and one is made ahead: <see cref="Ahead"/>); the
/// model and what it last knew stay, so the next open draws at once. In an invisible test it follows TestQuiet (never activated); a test the PC shows takes the keyboard.
/// </summary>
[Mantle.App.Shell.Surface("settings", AtStart = true)]
internal sealed partial class SettingsSurface : Mantle.App.Shell.ISurface, Mantle.App.Shell.ISurfaceSaysGone
{
    public const double Radius = 8, WDip = 1040, HDip = 700, MinW = 760, MinH = 520, Air = 12, HeaderDip = 56, SideDip = 244, PageDip = 780;

    // ---- what the feature calls (host thread) ----

    static volatile SettingsSurface? _live;
    static JsonElement? _place;                                            // the saved place, read once (UI thread)

    /// <summary>The window opens, or comes to the front, at <paramref name="nav"/> (nothing named = where it was). Null =
    /// asked (a failure there is logged and told back as settings.closed), else why not.</summary>
    public static string? Ask(JsonObject nav)
    {
        var s = _live;
        if (s == null) return "the Settings window is not set up yet (Mantle is still starting)";
        if (SettingsDesk.Model() is not { } model) return "the Settings window has no pages yet (Mantle is still starting)";
        string via = nav["via"] is JsonValue v && v.TryGetValue(out string? t) ? t : "open";
        model.Open((JsonObject)nav.DeepClone());
        model.Show(true);
        string where = nav["section"] is JsonValue sec && sec.TryGetValue(out string? at) ? " at " + at : "";
        long asked = System.Diagnostics.Stopwatch.GetTimestamp();         // NOTE-907: the times count from here
        if (s._ctx.Dispatcher.TryEnqueue(() => s.Open(via, where, asked))) return null;
        model.Closed();
        return "the UI thread is gone (Mantle is closing)";
    }

    /// The window closes on its UI thread. Null = asked, else why not.
    public static string? Close(string why)
    {
        var s = _live;
        if (s == null) return "the Settings window is not set up";
        return s._ctx.Dispatcher.TryEnqueue(() => s.CloseNow(why, told: true)) ? null : "the UI thread is gone (Mantle is closing)";
    }

    // ---- keep ready (Core's KeepReadyWindow says when) ----

    static volatile bool _keep;

    /// Any thread: from now on a closed window is hidden (true) or destroyed (false).
    public static void Keep(bool on) => _keep = on;

    /// Host thread: the window is made and stays hidden until its key. Null = asked, else why not.
    public static string? Ahead()
    {
        if (_live is not { } s) return "Mantle's windows are resting";
        if (SettingsDesk.Model() == null) return "it has no pages yet";
        return s._ctx.Dispatcher.TryEnqueue(s.MakeAhead) ? null : "Mantle is closing";
    }

    /// Any thread: a hidden window is let go; one on screen stays, and is destroyed when it closes.
    public static void DropKept(string why)
    {
        if (_live is { } s) s._ctx.Dispatcher.TryEnqueue(() => { if (!_keep && s.Kept) { s.LetGo(); s._ctx.Log.Line("the kept window was let go (" + why + ")"); } });
    }

    /// Made and hidden: not on screen, not on its way out, not half made.
    bool Kept => _win != null && !_shown && !_closing && !_opening;

    void MakeAhead()
    {
        if (!_keep || _win != null || _opening) return;
        try
        {
            Make();
            Draw();
            StopTimers();
            _ctx.Log.Line("made ahead and kept hidden: keep ready is on");
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            _ctx.Log.Line($"could not be made ahead ({PlatformWords.Kind(x)}); it opens fresh");
            LetGo();
        }
    }

    /// It is open, but minimised or behind another window: Win+I brings it forward instead of closing it.
    public static bool Behind() => _live is { _shown: true } s && (s._minimized || (!Quiet && !s._focused));

    /// What the window is painted with, in its panel's own words (About says it); null = there is no window. Any thread: two reads.
    public static string? Glass() => _live?._lev?.State;

    /// The window's handle in decimal, for a Windows prompt that must open over it; null while closed.
    public static string? Owner() => _live is { _shown: true } s && s._hwnd != IntPtr.Zero ? s._hwnd.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>Windows' folder dialog over the window, which gets the focus back after.</summary>
    public static async System.Threading.Tasks.Task<SettingsFeature.FolderPick> Pick(string title, string? start)
    {
        var s = _live;
        if (s == null || !s._shown) return new(null, SettingsFeature.NotOpen);
        if (s._picking) return new(null, "one is open already");
        s._picking = true;
        try { return await FolderDialog.Pick(s._hwnd, title, start).ConfigureAwait(false); }
        finally
        {
            if (!s._ctx.Dispatcher.TryEnqueue(() => { s._picking = false; if (s._shown && !s._ctx.Test) Win32.SetForegroundWindow(s._hwnd); })) s._picking = false;
        }
    }

    // ---- state ----

    Action? _saysGone;
    Action? Mantle.App.Shell.ISurfaceSaysGone.Gone { get => _saysGone; set => _saysGone = value; }

    volatile bool _picking, _shown, _focused, _minimized;
    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub;
    Window? _win;
    IntPtr _hwnd;
    Grid _root = null!, _panelGrid = null!;
    Border _panel = null!;
    LevitatePanel? _lev;
    bool _dark, _closing, _ownMax, _fixing, _opening;
    int _drawQueued;
    RectInt32 _beforeMax;
    double _scale = 1;
    DispatcherQueueTimer? _placeT;

    public bool Shown => _shown;
    /// An invisible test. A test the PC shows takes the keyboard like the real window, or no key test can reach it (as Files does).
    static bool Quiet => Mantle.App.Host.Quiet;
    Mantle.App.Shell.Diagnostics.OpenWatch? _timing;                         // NOTE-906..911: how long an open takes, one log line

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _ink = new OwnedInk(_dark, ctx.Log.Line);
        _themeSub = ctx.On<Mantle.Core.Look.ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark && _win != null) return;
            _dark = d;
            if (_win != null) ApplyTheme();
        });
        SettingsDesk.Changed += DrawSoon;
        _timing = new(ctx.Dispatcher, ctx.Log.Line, () => _hwnd, ctx.Test);
        _live = this;
        ctx.Log.Line("listening for Win+I and Settings links; no window until the first open");
    }

    /// Any thread: many changes in a row are one draw.
    void DrawSoon()
    {
        if (!_shown || Interlocked.Exchange(ref _drawQueued, 1) == 1) return;
        if (!_ctx.Dispatcher.TryEnqueue(() => { Interlocked.Exchange(ref _drawQueued, 0); if (_shown) Draw(); })) Interlocked.Exchange(ref _drawQueued, 0);
    }

    // ---- open and close: made each time ----

    async void Open(string via, string where, long asked)
    {
        if (_opening) return;
        string step = "again";
        try
        {
            if (_win != null && !_closing && _shown)
            {
                if (_win.AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized) op.Restore();
                if (!Quiet) { Win32.ShowWindow(_hwnd, Win32.SW_SHOW); Raise(); }
                _ctx.Log.Line("brought to the front (" + via + ")");
                Draw();
                _ = _ctx.CallAsync("settings.shown");
                return;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (_place == null)
            {
                step = "the saved place";
                _opening = true;
                var r = await _ctx.CallAsync("settings.place");
                _opening = false;
                if (!r.Ok) _ctx.Log.Line("the saved place could not be read (" + r.Error + "); centred instead");
                _place = r.Ok ? r.Result.Copied() : default(JsonElement);   // a first open has no saved place: an empty answer, which centres it
            }
            step = "Make";
            bool kept = Kept;
            _timing?.Start(asked, kept, via, where, kept && _waits);
            if (kept) Unfold(); else Make();
            step = "PlaceWindow";
            PlaceWindow(_place.Value);
            step = "Draw";
            _shown = true;
            _closing = false;
            Draw();
            step = "Show";
            WindowFrame.Off(_hwnd);                                         // no bare frame before the island is there
            if (Quiet) _win!.AppWindow.Show(false);
            else { _win!.Activate(); Raise(); }
            _timing?.Shown();
            _ = _ctx.CallAsync("settings.shown");                          // PKG-048: without this word Win+I opens Windows Settings after 1 s
            if (kept) LevPlace();                                           // the same size and place as last time raises no event of its own
            Play(true, WindowFrame.BackAfter(_hwnd));
            SettingsDesk.Do(m => m.Show(true));                            // a close that crossed this open does not leave it asleep
            _ctx.Log.Line($"shown ({via}{(kept ? ", it was kept ready" : "")}) in {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception x) when (x is not OutOfMemoryException)       // async void: whatever gets past here takes the whole of Mantle down
        {
            _opening = false;
            if (step != "again") _timing?.Failed();
            _ctx.Log.Line($"did not open at {step}: {PlatformWords.Kind(x)}");
            if (step != "again") LetGo();
            SettingsDesk.Do(m => m.Closed());
            _ = _ctx.CallAsync("settings.closed", new JsonObject { ["failed"] = "Windows did not let Mantle make its window" });
        }
    }

    /// The kept window as a new one would be: neither minimised nor maximised.
    void Unfold()
    {
        _ownMax = false; _minimized = false; _focused = false;
        if (_win!.AppWindow.Presenter is not OverlappedPresenter { State: not OverlappedPresenterState.Restored } p) return;
        _fixing = true;
        try { p.Restore(); } finally { _fixing = false; }
    }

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
        _lev?.Release(); _lev = null;
        _win = null; _hwnd = IntPtr.Zero; _focused = false; _minimized = false; _ownMax = false;
        ForgetFrame();
        WindowTies.Empty(_root, _panel, _panelGrid, _side, _crumb, _links, _cards, _foot, _said, _fault, _down, _found, _foundNone, _page, _scroll);
    }

    void Make()
    {
        ForgetFrame();                                                      // opened again while the last window still sinks out: nothing of it is kept
        _ownMax = false; _minimized = false; _focused = false;
        Build();
        _win = new Window { Title = Mantle.Core.Features.Settings.SettingsModel.Title, Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = true; p.IsMaximizable = true; p.IsMinimizable = true;
        p.SetBorderAndTitleBar(true, false);                                // the system's resize grips, no title bar
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = !_ctx.Test;
        _win.SystemBackdrop = new TransparentBackdrop();
        var ties = new WindowTies(_win, "settings");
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
        ties.Activated((_, a) => { if (ReferenceEquals(win, _win)) _focused = a.WindowActivationState != WindowActivationState.Deactivated; });   // not an old window's last word
        ties.Changed(OnChanged);
        ties.Closing((_, a) =>
        {
            if (_closing || !ReferenceEquals(win, _win)) return;
            a.Cancel = true;
            CloseNow("closed", told: false);
        });
        var root = _root;
        root.SizeChanged += (_, _) => { if (!ReferenceEquals(root, _root)) return; DragRegions(); LevPlace(); Sized(); };
        ties.Screen(root, (_, _) =>                                         // on another screen, or Windows' scale changed
        {
            if (_closing || !ReferenceEquals(root, _root) || root.XamlRoot is not { } now || Math.Abs(_scale - now.RasterizationScale) < .001) return;
            _scale = now.RasterizationScale;
            DragRegions(); LevPlace();
        });
        ApplyTheme();
        _ctx.Log.Line("made the window (" + (!_ctx.Test ? "live" : Quiet ? "test: never activated, alpha 0, click-through" : "test, visible: takes the keyboard") + ")");
    }

    /// <summary>The theme pass: every brush this window owns takes its token's colour in place, so nothing is made again and no
    /// control's colour key is written while it is in a window (COMException 0x800F0902). Focus and half-typed words stay.</summary>
    void ApplyTheme()
    {
        WindowFrame.Theme(_hwnd, _dark, _ctx.Log.Line);
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _ink.Theme(_dark);
        _lev?.Theme(_dark);
        if (_ctx.Test) _ctx.Log.Line($"theme {(_dark ? "dark" : "light")}: title ink {OwnedInk.Hex(B("LvBarInk").Color)}, field {OwnedInk.Hex(B("LvBarFillOn").Color)}, Close ink {OwnedInk.Hex(B("LvBarInk2").Color)} ({_ink.Count} brushes repainted in place)");
    }

    void Build()
    {
        var r = new CornerRadius(Radius);
        _ink = new OwnedInk(_dark, _ctx.Log.Line);
        _brushes.Clear();
        _lev = new LevitatePanel("settings", r);
        _panelGrid = new LauncherGrid(AutomationControlType.Window) { CornerRadius = r, Background = new SolidColorBrush(default) };
        Named(_panelGrid, "settings.island", SettingsModel.Title);
        foreach (var layer in _lev.Layers) _panelGrid.Children.Add(layer);
        _panelGrid.Children.Add(Body());
        _panelGrid.PointerEntered += (_, _) => _lev?.Hover(true);
        _panelGrid.PointerExited += (_, _) => _lev?.Hover(false);
        _panel = new Border { CornerRadius = r, Child = _panelGrid };
        _root = new Grid { Background = new SolidColorBrush(default) };
        _root.Children.Add(_panel);
        _root.PreviewKeyDown += OnKey;
        _root.CharacterReceived += OnTyped;
        _root.PointerPressed += (_, e) =>
        {
            var p = e.GetCurrentPoint(_root).Properties;                    // a mouse's own back and forward buttons
            if (p.IsXButton1Pressed) SettingsDesk.Do(m => m.Back());
            else if (p.IsXButton2Pressed) SettingsDesk.Do(m => m.Forward());
        };
    }

    // ---- the window's own icon and taskbar identity (as FilesWindow.Identity) ----

    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, in Guid iid, out IntPtr store);
    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Set; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PropValue { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Text; }

    unsafe void Identity()
    {
        string icon = System.IO.Path.Combine(AppContext.BaseDirectory, "icons", "mantle-settings.ico");
        if (!System.IO.File.Exists(icon)) _ctx.Log.Line("the window has no icon of its own: icons\\mantle-settings.ico is missing beside the app");
        else
            try { _win!.AppWindow.SetIcon(icon); }
            catch (Exception e) { _ctx.Log.Line($"the window's icon was not set ({e.GetType().Name})"); }
        int hr = SHGetPropertyStoreForWindow(_hwnd, new Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), out IntPtr store);
        if (hr >= 0 && store != IntPtr.Zero)
        {
            var key = new PropKey { Set = new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), Id = 5 };   // PKEY_AppUserModel_ID
            var value = new PropValue { Type = 31, Text = Marshal.StringToCoTaskMemUni(Mantle.Core.Features.WindowList.StandIns.Settings.Aumid) };
            var v = *(IntPtr**)store;
            hr = ((delegate* unmanaged<IntPtr, PropKey*, PropValue*, int>)v[6])(store, &key, &value);
            if (hr >= 0) hr = ((delegate* unmanaged<IntPtr, int>)v[7])(store);
            Marshal.FreeCoTaskMem(value.Text);
            ((delegate* unmanaged<IntPtr, uint>)v[2])(store);
        }
        if (hr < 0) _ctx.Log.Line($"the window's taskbar identity was not set (0x{hr:X8})");
    }

    /// The saved place if it still is on a screen, else 1040 x 700 centred on the work area with the pointer.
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
    /// edge), the place saved 500 ms after the last move, and the model told when it is minimised or back.</summary>
    void OnChanged(AppWindow w, AppWindowChangedEventArgs e)
    {
        if (_fixing) return;
        if (e.DidPresenterChange || e.DidSizeChange || e.DidPositionChange)
        {
            if (w.Presenter is OverlappedPresenter p)
            {
                bool min = p.State == OverlappedPresenterState.Minimized;
                if (min != _minimized) { _minimized = min; SettingsDesk.Do(m => m.Show(!min)); }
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
        _ = _ctx.CallAsync("settings.place", at);
    }

    /// <summary>The header is the drag area, except its controls: Back, the pages above this one, the find field, Minimise and Close.</summary>
    void DragRegions()
    {
        if (_win == null) return;
        try
        {
            double w = _root.ActualWidth, right = w - Air - 2 * 32 - 4, find = right - Air - FindW(w), back = SideDip + 8 + 32 + 4;
            if (_crumb.Children.OfType<Button>().LastOrDefault() is { ActualWidth: > 0 } up) back = up.TransformToVisual(_root).TransformPoint(new Windows.Foundation.Point(up.ActualWidth, 0)).X + 4;
            RectInt32 r(double x, double to) => new((int)Math.Round(x * _scale), 0, (int)Math.Round(Math.Max(0, to - x) * _scale), (int)Math.Round(HeaderDip * _scale));
            InputNonClientPointerSource.GetForWindowId(_win.AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption, new[] { r(0, SideDip + 4), r(back, find - 4) });
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            _ctx.Log.Line("the header could not be made the drag area (" + e.GetType().Name + "); the window moves only by keyboard (Alt+Space)");
        }
    }

    void LevPlace()
    {
        if (_win == null || _lev == null) return;
        var a = _win.AppWindow;
        var area = DisplayArea.GetFromWindowId(a.Id, DisplayAreaFallback.Nearest);
        if (area == null) return;
        double s = _scale;
        var o = area.OuterBounds;
        _lev.Place(o.Width / s, o.Height / s, (a.Position.X - o.X) / s, (a.Position.Y - o.Y) / s, _root.ActualWidth, _root.ActualHeight, _dark);
    }

    /// LiftIn on open, SinkOut on close; reduced motion: a 120 ms fade only.
    void Play(bool inward, Action? done)
    {
        Track[] tracks = LevitateMotion.Reduced()
            ? new[] { new Track("opacity", inward ? 0 : 1, inward ? 1 : 0, 120, 0, LevitateTokens.Ease) }
            : inward ? Motion.LiftIn : Motion.SinkOut;
        LevitateMotion.Play(_panel, tracks, done, 0.5, 0.5);
    }

    /// Close (its button, Alt+F4, the bar): it sinks out, then the window is destroyed, or hidden while it is kept ready. <paramref name="told"/> = the feature asked.
    void CloseNow(string why, bool told)
    {
        if (_win == null || _closing || !_shown) return;
        if (_placeT is { IsRunning: true } t) OnPlaceTick(t, t);             // moved a moment ago: that place counts too
        _closing = true;
        _shown = false;
        _timing?.Gone();
        StopTimers();
        _ctx.Log.Line("closing (" + why + ")");
        SettingsDesk.Do(m => m.Closed());
        if (!told) _ = _ctx.CallAsync("settings.closed");
        var win = _win;
        var lev = _lev;
        IntPtr h = _hwnd;
        WindowFrame.Off(h);                                                 // nothing but the island sinks out
        Play(false, () =>
        {
            if (_keep && ReferenceEquals(_win, win))
            {
                WindowFrame.Keep(h);
                lev?.Down();
                _closing = false;
                _ctx.Log.Line("hidden: keep ready is on");
                _saysGone?.Invoke();
                return;
            }
            WindowFrame.Close(win);                                         // off the screen first, then taken down
            if (!ReferenceEquals(_win, win)) { lev?.Release(); return; }   // it was opened again meanwhile
            Forget();
            _closing = false;
            _ctx.Log.Line("destroyed");
            _saysGone?.Invoke();
        });
    }

    public void Show(string why) => _ = _ctx.CallAsync("settings.open", new JsonObject { ["via"] = why });
    public void Hide(string why) => CloseNow(why, told: false);

    public void Destroy(string why)
    {
        _themeSub?.Dispose();
        SettingsDesk.Changed -= DrawSoon;
        if (ReferenceEquals(_live, this)) _live = null;
        StopTimers();
        _timing?.Gone();
        bool up = _shown;
        _closing = true;
        _shown = false;
        WindowFrame.Close(_win);
        Forget();
        if (up) SettingsDesk.Do(m => m.Closed());
        _ctx?.Log.Line("destroyed (" + why + ")");
    }
}
