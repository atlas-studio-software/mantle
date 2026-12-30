using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Clips;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using static Mantle.App.Surfaces.Clips.ClipsUi;
using VirtualKey = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Clips;

/// <summary>The Clips gallery (CLIPS-061..109): a real window, "Clips", over Windows' own Captures folder. This file is the
/// window, its header and its keys; ClipsGallery.List.cs the grid, ClipsGallery.View.cs the viewer, the trim and what can be done
/// with a clip. Closing destroys it: no window, player, picture or timer is left.
/// UI Automation / tests: clips.gal (the panel), .all .video .image (filters), .folder .min .max .close, .banner, .empty, .grid,
/// .card.N (N = place in the list), .toast .undo; the viewer's ids are in ClipsGallery.View.cs.</summary>
internal sealed partial class ClipsGallery
{
    public const string Title = "Clips";
    const double HeaderDip = 48, MinW = 640, MinH = 420, Air = 12;

    readonly ISurfaceContext _ctx;
    Window? _win;
    IntPtr _hwnd;
    double _scale = 1;
    LauncherGrid? _panel;
    LevitatePanel? _lev;
    bool _dark, _shown, _closing, _fixing, _ownMax;
    RectInt32 _beforeMax;

    Grid _body = null!;
    StackPanel _tabs = null!;
    Button _folder = null!, _maxB = null!;
    TextBlock _maxGlyph = null!;
    FrameworkElement _winBtns = null!;

    public ClipsGallery(ISurfaceContext ctx) { _ctx = ctx; }
    public bool Shown => _shown;

    static bool Caught(Exception e) => e is COMException or InvalidOperationException or ArgumentException or XamlParseException;

    // ---- drawing --------------------------------------------------------------------------------------------------------------

    static string Tab(string name, string word) =>
        $"<ToggleButton x:Name='{name}' Style='" + ClipsUi.Ref("Tab") + $"' Height='26'><Grid Height='26'><Border x:Name='{name}On' CornerRadius='{{ThemeResource LgRCtlCorner}}' Background='{{ThemeResource LgFillStrong}}' BorderBrush='{{ThemeResource LgEdgeOut}}' BorderThickness='1' Opacity='0'/>" +
        $"<StackPanel Orientation='Horizontal' Spacing='6' Margin='10,0' VerticalAlignment='Center'>{Txt("", "12.5", "LgInk", $"Text='{word}'")}{Txt(name + "N", "11.5", "LgInk3", "VerticalAlignment='Center'")}</StackPanel></Grid></ToggleButton>";

    static string Xaml() =>
        $"<Grid {Ns}><Grid.Resources>" +
        ClipsUi.Style("Tab", "", "LgInk", "8", type: "ToggleButton") + ClipsUi.Style("Quiet", "", "LgInk", "8") + ClipsUi.Style("Soft", "LgSunk", "LgInk", "8") +
        ClipsUi.Style("Main", "LgAcc", "LgAccOn", "8") + ClipsUi.Style("Round", "LgFillPop", "LgInk", "30") +
        "</Grid.Resources><Grid.RowDefinitions><RowDefinition Height='48'/><RowDefinition Height='Auto'/><RowDefinition Height='*'/></Grid.RowDefinitions>" +
        // the header
        "<Grid Padding='16,0,8,0' ColumnSpacing='10'><Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
        "<TextBlock Text='Clips' FontFamily='{ThemeResource LgFontDisplay}' FontSize='14' FontWeight='SemiBold' Foreground='{ThemeResource LgInk}' VerticalAlignment='Center'/>" +
        "<Border Grid.Column='1' Background='{ThemeResource LgSunk}' CornerRadius='10' Padding='2' VerticalAlignment='Center'><StackPanel x:Name='Tabs' Orientation='Horizontal' Spacing='2'>" +
        Tab("TabAll", "All") + Tab("TabVideo", "Videos") + Tab("TabImage", "Screenshots") + "</StackPanel></Border>" +
        "<Button x:Name='Folder' Grid.Column='3' Style='" + ClipsUi.Ref("Soft") + "' Height='30' Padding='12,0' Content='Open folder' VerticalAlignment='Center'/>" +
        "<StackPanel x:Name='WinBtns' Grid.Column='4' Orientation='Horizontal' Spacing='2' VerticalAlignment='Center'>" +
        "<Button x:Name='Min' Style='" + ClipsUi.Ref("Quiet") + "' Width='32' Height='32'>" + Glyph("E921", "10", "LgInk2") + "</Button>" +
        "<Button x:Name='Max' Style='" + ClipsUi.Ref("Quiet") + "' Width='32' Height='32'>" + Glyph("E922", "10", "LgInk2", "x:Name='MaxGlyph'") + "</Button>" +
        "<Button x:Name='X' Style='" + ClipsUi.Ref("Quiet") + "' Width='32' Height='32'>" + Glyph("E8BB", "10", "LgInk2") + "</Button></StackPanel></Grid>" +
        // what went wrong, over the grid
        "<Border x:Name='Banner' Grid.Row='1' Margin='16,0,16,8' Padding='12,9' CornerRadius='{ThemeResource LgRCtlCorner}' Background='{ThemeResource LgWarnSoft}' Visibility='Collapsed'>" + Txt("BannerText", "12", "LgWarn", "TextWrapping='Wrap'") + "</Border>" +
        // the clips
        "<ScrollViewer x:Name='Scroll' Grid.Row='2' HorizontalScrollBarVisibility='Disabled' VerticalScrollBarVisibility='Auto' IsTabStop='True' UseSystemFocusVisuals='False'><Canvas x:Name='Board' HorizontalAlignment='Left' VerticalAlignment='Top'/></ScrollViewer>" +
        "<StackPanel x:Name='Empty' Grid.Row='2' HorizontalAlignment='Center' VerticalAlignment='Center' MaxWidth='360' Visibility='Collapsed'>" +
        "<Border Width='52' Height='52' CornerRadius='{ThemeResource LgRCorner}' Background='{ThemeResource LgTile}' HorizontalAlignment='Center' Margin='0,0,0,12'>" + Glyph("E8B2", "22", "LgInk2", "HorizontalAlignment='Center' VerticalAlignment='Center'") + "</Border>" +
        Txt("EmptyTitle", "15", "LgInk", "FontWeight='SemiBold' LineHeight='20' HorizontalAlignment='Center'") + Txt("EmptyText", "12.5", "LgInk2", "TextWrapping='Wrap' TextAlignment='Center' LineHeight='22' Margin='0,4,0,0'") + "</StackPanel>" +
        ViewXaml() +
        // one toast at a time
        "<Border x:Name='Toast' Grid.Row='1' Grid.RowSpan='2' HorizontalAlignment='Center' VerticalAlignment='Bottom' Margin='16,0,16,18' MaxWidth='560' MinHeight='38' Padding='14,4,8,4' CornerRadius='{ThemeResource LgRCorner}' Background='{ThemeResource LgFillPop}' BorderBrush='{ThemeResource LgEdgeOut}' BorderThickness='1' Visibility='Collapsed'>" +
        "<Grid ColumnSpacing='10'><Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" + Txt("ToastText", "12.5", "LgInk", "TextWrapping='Wrap' VerticalAlignment='Center' Margin='0,5,6,5'") +
        "<Button x:Name='ToastUndo' Grid.Column='1' Style='" + ClipsUi.Ref("Quiet") + "' Height='28' Padding='10,0' VerticalAlignment='Center'>" + Txt("", "12.5", "LgAcc", "Text='Undo' FontWeight='SemiBold'") + "</Button></Grid></Border></Grid>";

    void Make()
    {
        _body = (Grid)XamlReader.Load(Xaml());
        _tabs = _body.Named<StackPanel>("Tabs"); _folder = _body.Named<Button>("Folder"); _winBtns = _body.Named<FrameworkElement>("WinBtns");
        _maxB = _body.Named<Button>("Max"); _maxGlyph = _body.Named<TextBlock>("MaxGlyph");
        Button min = _body.Named<Button>("Min"), x = _body.Named<Button>("X");
        Id(_folder, "clips.gal.folder", "Open folder", "Open the Captures folder in File Explorer");
        Id(min, "clips.gal.min", "Minimize", "Minimize"); Id(_maxB, "clips.gal.max", "Maximize", "Maximize"); Id(x, "clips.gal.close", "Close", "Close (Ctrl+W)");
        _folder.Click += (_, _) => _ = FolderAsync();
        min.Click += (_, _) => Op("min", _ownMax);
        _maxB.Click += (_, _) => Op("max", !_ownMax);
        x.Click += (_, _) => Close("its close button");
        MakeList();
        MakeView();

        var r = (CornerRadius)Application.Current.Resources["LgRCtlCorner"];
        _lev = new LevitatePanel("clips", r);
        _panel = new LauncherGrid(AutomationControlType.Pane) { CornerRadius = r, Background = new SolidColorBrush(default) };
        foreach (Border l in _lev.Layers) _panel.Children.Add(l);
        _panel.Children.Add(_body);
        _panel.Children.Add((Border)XamlReader.Load($"<Border {Ns} IsHitTestVisible='False' CornerRadius='{{ThemeResource LgRCtlCorner}}' BorderThickness='1' BorderBrush='{{ThemeResource LgEdgeOut}}'/>"));
        Id(_panel, "clips.gal", "Clips");
        _panel.PreviewKeyDown += OnKey;

        _win = new Window { Title = Title, Content = _panel };
        var p = OverlappedPresenter.Create();
        p.IsResizable = true; p.IsMaximizable = true; p.IsMinimizable = true;
        p.SetBorderAndTitleBar(true, false);                    // the system's border and grips; the header is drawn here
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = !_ctx.Test;
        _win.SystemBackdrop = new TransparentBackdrop();
        var ties = new WindowTies(_win, "clips");
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        int round = Win32.DWMWCP_ROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        if (_ctx.Test) ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW;
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Mantle.App.Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;
        ties.Changed(OnChanged);
        ties.Closing((_, a) => {
            if (_closing) return;
            a.Cancel = true;                                    // Alt+F4 and the bar's Close sink out like its own button
            Close("closed");
        });
        _panel.SizeChanged += (_, _) => { DragRegions(); LevPlace(); };
        _tabs.SizeChanged += (_, _) => DragRegions();           // the counts change their width
        // the arrows and Delete work from the first moment: left alone, WinUI gives the keys to the first tab, with a ring on it
        Window mine = _win;
        bool first = true;
        _panel.Loaded += (_, _) => FocusList(mine);
        ties.Activated((_, a) => {
            if (!first || a.WindowActivationState == WindowActivationState.Deactivated) return;
            first = false;
            _ctx.Dispatcher.PostUi("the gallery has the keys", () => FocusList(mine));
        });
        Theme(_dark);
        _ctx.Log.Line("made the gallery's window");
    }

    public void Theme(bool dark)
    {
        _dark = dark;
        if (_panel == null) return;
        WindowFrame.Theme(_hwnd, dark, _ctx.Log.Line);
        _panel.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(dark);
    }

    // ---- open and close --------------------------------------------------------------------------------------------------------

    Mantle.App.Shell.Diagnostics.OpenWatch? _timing;                         // PKG-047: how long an open takes, one log line

    /// clips.open: a new window, or the one there is, restored and in front.
    public void Open()
    {
        long asked = System.Diagnostics.Stopwatch.GetTimestamp();
        try {
            if (_win != null && !_closing) {
                if (_win.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } op) op.Restore();
                Front();
                Tell();
                return;
            }
            if (_win != null) Gone(_win);                       // still sinking out: let that one go now, then a new one
            _closing = false; _ownMax = false;
            _timing ??= new(_ctx.Dispatcher, _ctx.Log.Line, () => _hwnd, _ctx.Test);
            _timing.Start(asked, warm: false, "clips.open");   // a new window every time
            Make();
            Spot();
            WindowFrame.Off(_hwnd);                             // no bare frame before the island is there
            if (_ctx.Test) _win!.AppWindow.Show(false); else _win!.Activate();
            Front();
            _shown = true;
            _timing.Shown();
            Play(true, WindowFrame.BackAfter(_hwnd));
            Tell();
            _ = LoadAsync();
            _ctx.Log.Line("the gallery is up");
        }
        catch (Exception e) when (Caught(e)) {
            string why = $"its window could not be made ({PlatformWords.Why(e)})";
            _timing?.Failed();
            _ctx.Log.Line("the gallery did not open: " + why);
            if (_win is { } w) Gone(w);
            ClipsBridge.It.GalleryFailed(why);
        }
    }

    void FocusList(Window of)
    {
        if (ReferenceEquals(of, _win) && !_closing && _view.Length == 0 && !CardFocused()) _scroll.Focus(FocusState.Programmatic);
    }

    void Front()
    {
        if (_ctx.Test) return;
        Win32.ShowWindow(_hwnd, Win32.SW_SHOW);
        Win32.SetForegroundWindow(_hwnd);
    }

    /// In the middle of the bar's display, 80 DIP smaller than its work area at most.
    void Spot()
    {
        var wa = DisplayArea.Primary.WorkArea;
        double s = _scale;
        ClipsRect g = ClipsCore.GallerySpot(new ClipsRect(0, 0, (int)(wa.Width / s), (int)(wa.Height / s)));
        _win!.AppWindow.MoveAndResize(new RectInt32(wa.X + (int)Math.Round(g.X * s), wa.Y + (int)Math.Round(g.Y * s), (int)Math.Round(g.Width * s), (int)Math.Round(g.Height * s)));
    }

    void Tell()
    {
        if (_win == null) return;
        var a = _win.AppWindow;
        ClipsBridge.It.GalleryAt((a.Position.X + a.Size.Width / 2, a.Position.Y + a.Size.Height / 2), _ownMax);
    }

    public void Op(string op, bool max)
    {
        if (_win == null || _closing) return;
        switch (op) {
            case "close": Close("asked to"); break;
            case "min": (_win.AppWindow.Presenter as OverlappedPresenter)?.Minimize(); break;
            case "max": Fill(max); break;
        }
    }

    /// "Maximised" is the work area less 12 all round, like every Mantle window.
    void Fill(bool on)
    {
        if (_win == null || on == _ownMax) return;
        var w = _win.AppWindow;
        _fixing = true;
        try {
            if (on) {
                _beforeMax = new RectInt32(w.Position.X, w.Position.Y, w.Size.Width, w.Size.Height);
                var wa = (DisplayArea.GetFromWindowId(w.Id, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary).WorkArea;
                int a = (int)Math.Round(Air * _scale);
                w.MoveAndResize(new RectInt32(wa.X + a, wa.Y + a, wa.Width - 2 * a, wa.Height - 2 * a));
            }
            else w.MoveAndResize(_beforeMax);
            _ownMax = on;
        }
        finally { _fixing = false; }
        _maxGlyph.Text = on ? "\uE923" : "\uE922";
        AutomationProperties.SetName(_maxB, on ? "Restore" : "Maximize");
        Tip(_maxB, on ? "Restore" : "Maximize");
        LevPlace();
        Tell();
    }

    void OnChanged(AppWindow w, AppWindowChangedEventArgs e)
    {
        if (_fixing || _closing || !(e.DidPresenterChange || e.DidSizeChange || e.DidPositionChange)) return;
        if (w.Presenter is OverlappedPresenter p) {
            if (p.State == OverlappedPresenterState.Minimized) return;
            if (p.State == OverlappedPresenterState.Maximized) {
                _fixing = true;
                try { p.Restore(); } finally { _fixing = false; }
                Fill(!_ownMax);
                return;
            }
        }
        int mw = (int)Math.Round(MinW * _scale), mh = (int)Math.Round(MinH * _scale);
        if (e.DidSizeChange && (w.Size.Width < mw || w.Size.Height < mh)) {
            _fixing = true;
            try { w.Resize(new SizeInt32(Math.Max(mw, w.Size.Width), Math.Max(mh, w.Size.Height))); } finally { _fixing = false; }
        }
        LevPlace();
        Tell();
    }

    void LevPlace()
    {
        if (_win == null || _panel == null || _panel.ActualWidth < 1) return;
        var a = _win.AppWindow;
        var o = (DisplayArea.GetFromWindowId(a.Id, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary).OuterBounds;
        double s = _scale;
        _lev?.Place(o.Width / s, o.Height / s, (a.Position.X - o.X) / s, (a.Position.Y - o.Y) / s, _panel.ActualWidth, _panel.ActualHeight, _dark);
    }

    /// The header drags the window, except where its controls are.
    void DragRegions()
    {
        if (_win == null || _panel == null || _panel.ActualWidth < 1) return;
        try {
            double s = _scale;
            double At(FrameworkElement el) => el.TransformToVisual(_panel).TransformPoint(default).X;
            RectInt32 Rect(double from, double to) => new((int)Math.Round(from * s), 0, (int)Math.Round(Math.Max(0, to - from) * s), (int)Math.Round(HeaderDip * s));
            double tabs = At(_tabs) - 2, folder = At(_folder);
            InputNonClientPointerSource.GetForWindowId(_win.AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption,
                new[] { Rect(0, tabs), Rect(tabs + _tabs.ActualWidth + 4, folder), Rect(folder + _folder.ActualWidth, At(_winBtns)) });
        }
        catch (Exception e) when (Caught(e)) { _ctx.Log.Line($"the header could not be made the drag area ({e.GetType().Name}); the window moves only by keyboard (Alt+Space)"); }
    }

    void Play(bool inward, Action? done)
    {
        Track[] tracks = LevitateMotion.Reduced()
            ? new[] { new Track("opacity", inward ? 0 : 1, inward ? 1 : 0, 120, 0, LevitateTokens.Ease) }
            : inward ? Motion.LiftIn : Motion.SinkOut;
        LevitateMotion.Play(_panel!, tracks, done, 0.5, 0.5);
    }

    public void Close(string why)
    {
        if (_win == null || _closing) return;
        _closing = true; _shown = false;
        _timing?.Gone();
        _ctx.Log.Line("the gallery closes (" + why + ")");
        StopView(); StopList();
        Window win = _win;
        WindowFrame.Off(_hwnd);                                 // nothing but the island sinks out
        Play(false, () => { if (ReferenceEquals(_win, win)) Gone(win); });
        ClipsBridge.It.GalleryGone();
    }

    public void Drop(string why)
    {
        if (_win is not { } w) return;
        Gone(w);
        ClipsBridge.It.GalleryGone();
        _ctx.Log.Line("the gallery is gone (" + why + ")");
    }

    void Gone(Window win)
    {
        _closing = true; _shown = false;
        StopView(); StopList();
        WindowFrame.Close(win);                                 // off the screen first, then taken down
        _lev?.Release(); _lev = null;
        WindowTies.Empty(_panel, _body, _tabs, _board, _banner, _scroll, _viewer, _stage, _line, _rowTrim, _range, _toast);
        _win = null; _hwnd = IntPtr.Zero; _panel = null;
        _closing = false;
    }

    // ---- keys (CLIPS-084, 091, 092, 106) --------------------------------------------------------------------------------------

    static bool Down(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (_closing || Down(VirtualKey.Menu)) return;
        bool ctrl = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift);
        var focus = _panel?.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as DependencyObject : null;
        e.Handled = ctrl ? CtrlKey(e.Key) : _view.Length > 0 ? ViewKey(e.Key, shift, focus) : GridKey(e.Key, focus);
    }

    bool CtrlKey(VirtualKey k)
    {
        switch (k) {
            case VirtualKey.W: Close("Ctrl+W"); return true;
            case VirtualKey.Number1: Filter("all"); return true;
            case VirtualKey.Number2: Filter("video"); return true;
            case VirtualKey.Number3: Filter("image"); return true;
            case VirtualKey.Z when _undo.Length > 0: _ = UndoAsync(); return true;
            case VirtualKey.C when Current().Length > 0: _ = CopyAsync(Current()); return true;
            default: return false;
        }
    }

    /// The open clip, else the selected one.
    string Current() => _view.Length > 0 ? _view : _sel;
}
