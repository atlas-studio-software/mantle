using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.QuickSettings;
using Mantle.Core.Boot;
using Mantle.Core.Platform;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using FontFamily = Microsoft.UI.Xaml.Media.FontFamily;
using Words = Mantle.Core.Boot.FirstStart;

namespace Mantle.App.Surfaces.FirstStart;

/// <summary>
/// The first-start question: the words, one tick box, two buttons. Esc, closing it and "Not now" are the same answer. After
/// Start Mantle it says what it is doing, then closes; when something did not work it says that, with an OK.
/// The live Mantle's glass needs its helper and the wallpaper, and neither may run yet, so this one stands on the plain ground.
/// </summary>
internal sealed class FirstStartWindow
{
    const double WDip = 520;
    readonly FirstStartRun _run;
    readonly Action<string> _log;
    readonly Window _win;
    /// Taken on the UI thread, which builds this: Window.DispatcherQueue may be read there only.
    readonly Microsoft.UI.Dispatching.DispatcherQueue _queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    readonly IntPtr _hwnd;
    readonly OwnedInk _ink;
    readonly bool _test, _quiet;
    readonly StackPanel _page = new() { Spacing = 14, Padding = new Thickness(28, 26, 28, 24) };
    readonly StackPanel _said = new() { Spacing = 10, Padding = new Thickness(28, 26, 28, 24), Visibility = Visibility.Collapsed };
    readonly TextBlock _saidTitle, _saidText, _busy;
    readonly CheckBox _auto;
    readonly Button _start, _not, _ok;
    bool _working, _closing;

    public FirstStartWindow(FirstStartRun run, bool test, bool quiet, Action<string> log)
    {
        _run = run; _test = test; _quiet = quiet; _log = log;
        _ink = new OwnedInk(Application.Current.RequestedTheme == ApplicationTheme.Dark, log);

        // ---- the question ----
        run.Step = "being made (the question's words)";
        _page.Children.Add(Text(Words.Question, 20, "LgInk", "first.question", strong: true));
        if (run.Note is { } note) _page.Children.Add(Text(note, 13, "LgWarn", "first.note"));
        for (int i = 0; i < Words.Paragraphs.Count; i++) _page.Children.Add(Text(Words.Paragraphs[i], 13, "LgInk2", "first.words." + i));
        var back = new StackPanel { Spacing = 5 };
        back.Children.Add(Text(Words.BackTitle, 13, "LgInk", "first.back", strong: true));
        for (int i = 0; i < Words.Back.Count; i++) {
            var line = new Grid { ColumnSpacing = 8 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var dot = Text("\u2022", 13, "LgInk3", "first.dot." + i);
            AutomationProperties.SetAccessibilityView(dot, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var words = Text(Words.Back[i], 13, "LgInk2", "first.back." + i);
            Grid.SetColumn(words, 1);
            line.Children.Add(dot); line.Children.Add(words);
            back.Children.Add(line);
        }
        _page.Children.Add(back);
        run.Step = "being made (the tick box)";
        _auto = new CheckBox { Content = new TextBlock { Text = Words.Autostart, FontSize = 13 }, IsChecked = false, MinHeight = 32, Foreground = _ink.Of("LgInk") };
        QsLook.Tick(_auto, k => _ink.Of(k));
        AutomationProperties.SetAutomationId(_auto, "first.autostart");
        AutomationProperties.SetName(_auto, Words.Autostart);
        _page.Children.Add(_auto);

        _busy = Text(Words.Nothing, 12.5, "LgInk2", "first.status");
        _busy.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_busy, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        run.Step = "being made (Not now)";
        _not = Press(Words.NotNow, "first.notnow", false);
        run.Step = "being made (Start Mantle)";
        _start = Press(Words.Start, "first.start", true);
        _not.Click += (_, _) => NotNow();
        _start.Click += async (_, _) => await YesAsync();
        _page.Children.Add(Foot(_busy, _not, _start));

        // ---- the one thing to say afterwards ----
        run.Step = "being made (the answer's page)";
        _saidTitle = Text("", 20, "LgInk", "first.said.title", strong: true);
        _saidText = Text("", 13, "LgInk2", "first.said.text");
        _ok = Press(Words.Ok, "first.ok", true);
        _ok.Click += (_, _) => Close();
        _said.Children.Add(_saidTitle);
        _said.Children.Add(_saidText);
        _said.Children.Add(Foot(null, _ok));

        var root = new Grid { Background = _ink.Of("LgGround") };
        AutomationProperties.SetAutomationId(root, "first.root");
        root.Children.Add(_page);
        root.Children.Add(_said);
        root.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; if (_said.Visibility == Visibility.Visible) Close(); else NotNow(); } };

        run.Step = "being made (the window itself)";
        _win = new Window { Title = Words.Title, Content = root };
        run.Step = "being made (the window's frame)";
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = true;
        p.SetBorderAndTitleBar(true, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = !_test;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int round = Win32.DWMWCP_ROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        WindowFrame.Theme(_hwnd, Application.Current.RequestedTheme == ApplicationTheme.Dark, _log);
        if (_quiet) {
            long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
            Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
            Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        }
        _win.AppWindow.Closing += (_, a) => {
            if (_closing) return;
            a.Cancel = true;                                                // closing it is "Not now", unless an answer is being carried out
            if (_said.Visibility == Visibility.Visible) Close(); else NotNow();
        };
    }

    public void Show()
    {
        _run.Step = "being placed";
        Place(_page);
        _run.Step = "being shown";
        if (_quiet) { _win.AppWindow.Show(false); return; }
        _win.Activate();
        _run.Step = "given the focus";
        _start.Focus(FocusState.Programmatic);
        _log("first start: the question is shown");
    }

    /// Mantle was opened again while the question is open (any thread).
    public void ToFront() => _queue.TryEnqueue(() => {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || _closing || _quiet) return;
        if (_win.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        _win.Activate();
    });

    void NotNow()
    {
        if (_working || _closing) return;
        _run.Done(FirstAnswer.No);
        Close();
    }

    async Task YesAsync()
    {
        if (_working || _closing) return;
        _working = true;
        bool auto = _auto.IsChecked == true;
        _start.IsEnabled = _not.IsEnabled = _auto.IsEnabled = false;
        var q = _win.DispatcherQueue;
        FirstOutcome outcome;
        try { outcome = await Task.Run(() => FirstAnswer.Yes(_run, auto, words => q.TryEnqueue(() => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; _busy.Text = words; }))); }
        catch (Exception e) {
            _log("first start: the answer failed: " + PlatformWords.Kind(e));
            outcome = new(false, Mantle.Core.ExitCodes.Failed, Words.DidNotStart, "Something went wrong inside Mantle. Start it again from the Start menu.");
        }
        _working = false;
        _run.Done(outcome);
        if (outcome.Text == null) { Close(); return; }
        _saidTitle.Text = outcome.Title ?? "";
        _saidText.Text = outcome.Text;
        _page.Visibility = Visibility.Collapsed;
        _said.Visibility = Visibility.Visible;
        Place(_said);
        _ok.Focus(FocusState.Programmatic);
    }

    void Close()
    {
        if (_closing) return;
        _closing = true;
        WindowFrame.Close(_win);                                            // its ground is solid and nothing moves: off the screen, then gone
        _run.Leave();
    }

    /// As tall as its words, in the middle of the display with the pointer, never past its edge.
    void Place(StackPanel page)
    {
        double s = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;
        page.Measure(new global::Windows.Foundation.Size(WDip, double.PositiveInfinity));
        double h = page.DesiredSize.Height > 0 ? page.DesiredSize.Height : 470;
        Mantle.App.Surfaces.Bar.Frame.FrameNative.GetCursorPos(out var pt);
        var work = (DisplayArea.GetFromPoint(new PointInt32(pt.X, pt.Y), DisplayAreaFallback.Nearest) ?? DisplayArea.Primary).WorkArea;
        int w = Math.Min((int)Math.Ceiling(WDip * s), work.Width), t = Math.Min((int)Math.Ceiling(h * s) + 2, work.Height);
        _win.AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - w) / 2, work.Y + (work.Height - t) / 2, w, t));
    }

    TextBlock Text(string text, double size, string ink, string id, bool strong = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = _ink.Of(ink), FontFamily = Font(strong && size > 14 ? "LvFontDisplay" : "LvFontText") };
        if (strong) t.FontWeight = FontWeights.SemiBold;
        AutomationProperties.SetAutomationId(t, id);
        return t;
    }

    static FontFamily Font(string key) => Application.Current.Resources.TryGetValue(key, out var f) && f is FontFamily ff ? ff : FontFamily.XamlAutoFontFamily;

    Button Press(string label, string id, bool main)
    {
        var b = new Button { Content = new TextBlock { Text = label, FontSize = 13 }, MinWidth = 96, MinHeight = 34, Padding = new Thickness(16, 6, 16, 6), CornerRadius = new CornerRadius(8) };
        if (main) _ink.Dress(b, "LgAcc", "LgAccOn", true, hover: "LgAccStrong", pressed: "LgAccStrong", disabled: true, disabledFill: "LgTile", disabledInk: "LgInk3");
        else _ink.Dress(b, "LgTile", "LgInk", true, hover: "LgHover", pressed: "LgPress", disabled: true);
        AutomationProperties.SetAutomationId(b, id);
        AutomationProperties.SetName(b, label);
        return b;
    }

    static Grid Foot(FrameworkElement? left, params Button[] buttons)
    {
        var g = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (left != null) g.Children.Add(left);
        for (int i = 0; i < buttons.Length; i++) {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(buttons[i], i + 1);
            g.Children.Add(buttons[i]);
        }
        return g;
    }
}
