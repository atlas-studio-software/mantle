using System;
using System.Text.Json;
using Mantle.App.Native;
using Mantle.App.Shell.Popups;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Clipboard;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Clipboard;

/// <summary>
/// What the panel says about itself: the standing banner under the filter (switched off, not recording, the last copy was
/// skipped, the window it was opened over runs as administrator), the notice card over the foot (an act that failed, a paste
/// that did not arrive, no keyboard), and the keyboard: taken on open, checked once, handed back on close.
/// The card has a row of its own, so it never covers an item. Timers live only while a notice or a check is up.
/// </summary>
internal sealed partial class ClipboardSurface
{
    const int OwnNoticeMs = 5000, HostNoticeMs = 6000, KeyboardNoticeMs = 600_000, KeyboardCheckMs = 80, KeyboardSettleMs = 120, KeyboardWatchMs = 50;
    /// In a visible --test only: "1" = the panel takes the keyboard as in a live run; "refused" = as if Windows refused it.
    public const string KeysEnv = "MANTLE_TEST_CLIP_KEYS";
    /// --test only: "1" leaves the rows below the edge undrawn until something needs them (a key or a wheel that came early).
    public const string HoldEnv = "MANTLE_TEST_CLIP_HOLD";
    bool _holdRest;

    Border _banner = null!, _note = null!;
    TextBlock _bannerIcon = null!, _bannerText = null!, _noteT = null!, _noteX = null!;
    DispatcherQueueTimerLike? _noteTimer, _kbTimer;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _kbPoll;
    bool _takeKeys, _refuseKeys, _forNotice, _noKeyboard;
    int _hostNotices;
    IntPtr _prev;                                                          // the window in front before the open; zero = none, or Mantle's own

    void BuildNotes()
    {
        _bannerIcon = new TextBlock { Text = "\uE7BA", FontFamily = new FontFamily(Icons), FontSize = 12, Margin = new Thickness(0, 2, 8, 0), Foreground = _warn };
        AutomationProperties.SetAccessibilityView(_bannerIcon, AccessibilityView.Raw);
        _bannerText = new TextBlock { FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(_bannerText, "clip.banner");
        AutomationProperties.SetLiveSetting(_bannerText, AutomationLiveSetting.Polite);
        var b = new Grid();
        b.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        b.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_bannerText, 1);
        b.Children.Add(_bannerIcon); b.Children.Add(_bannerText);
        _banner = new Border { Margin = new Thickness(8, 8, 8, 0), Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(RowRadius), Background = _fill1, Child = b, Visibility = Visibility.Collapsed };

        var tri = new TextBlock { Text = "\uE7BA", FontFamily = new FontFamily(Icons), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = _warn };
        AutomationProperties.SetAccessibilityView(tri, AccessibilityView.Raw);
        _noteT = new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = _warn };
        AutomationProperties.SetAutomationId(_noteT, "clip.note.t");
        AutomationProperties.SetLiveSetting(_noteT, AutomationLiveSetting.Assertive);
        _noteX = new TextBlock { FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.Wrap, Foreground = _inkBrush };
        AutomationProperties.SetAutomationId(_noteX, "clip.note.x");
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(tri); top.Children.Add(_noteT);
        var words = new StackPanel { Spacing = 4 };
        words.Children.Add(top); words.Children.Add(_noteX);
        _note = new Border { Margin = new Thickness(8, 4, 8, 8), Padding = new Thickness(12), CornerRadius = new CornerRadius(8), Background = _fill2, BorderBrush = _hair, BorderThickness = new Thickness(1), Child = words, Visibility = Visibility.Collapsed };
    }

    /// The banner for this list and this open (ClipWords.Banner: which one comes first).
    void Banner(JsonElement? list)
    {
        var b = ClipWords.Banner(list, _arm);
        _banner.Visibility = b == null ? Visibility.Collapsed : Visibility.Visible;
        if (b == null) { _bannerText.Text = ""; return; }
        _bannerIcon.Visibility = b.Info ? Visibility.Collapsed : Visibility.Visible;
        _bannerText.Foreground = b.Info ? _ink2 : _inkBrush;
        if (_bannerText.Text == b.Text) return;
        _bannerText.Text = b.Text;
        Say(_bannerText);
    }

    /// A live region's new words, told to a screen reader when one listens.
    static void Say(FrameworkElement e)
    {
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            FrameworkElementAutomationPeer.CreatePeerForElement(e)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// clipboard.notice {title, text, ms}: a paste that failed or only copied. The panel is hidden by then: it comes back for the notice.
    void OnNotice(JsonElement p)
    {
        _hostNotices++;
        int ms = Num(p, "ms", out double m) && m > 0 ? (int)m : HostNoticeMs;
        Notice(Str(p, "title") ?? ClipWords.DidNotWork, Str(p, "text") is { Length: > 0 } t ? ClipWords.Sentence(t) : ClipWords.Sentence(ClipWords.NoAnswer), ms);
    }

    void Notice(string title, string text, int ms)
    {
        if (!EnsureWindow()) { _ctx.Log.Line("a notice could not be shown (no window): " + title); return; }
        NoticeOff();
        _noteT.Text = title; _noteX.Text = text;
        AutomationProperties.SetName(_noteT, title + ". " + text);         // an alert is read whole
        _note.Visibility = Visibility.Visible;
        _noteTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, ms, () => { _noteTimer = null; NoticeOff(); if (_forNotice) HideNow("notice"); });
        if (!_shown) ShowForNotice();
        Say(_noteT);
    }

    void NoticeOff()
    {
        _noteTimer?.Stop(); _noteTimer = null;
        if (_note == null || _note.Visibility == Visibility.Collapsed) return;
        _note.Visibility = Visibility.Collapsed;
        _noteT.Text = ""; _noteX.Text = "";
    }

    /// Inactive and on top, where the panel was: the keyboard stays with the app in front.
    void ShowForNotice()
    {
        if (_shadowKey.Length == 0) Place(default);
        if (_takeKeys) WatchFront();                                       // it has no keyboard to lose until the user clicks into it
        _win!.AppWindow.Show(false);
        WindowKinds.StripFrame(_hwnd);
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOMOVE | Win32.SWP_NOACTIVATE);
        _shown = _forNotice = true;
        _front?.Asked();
        _pasting = false;                                                  // it was not pasted: a row can be chosen again
        ++_seq;
        RestNow("a notice");                                               // the open it comes back from may have been closed before its last rows
        Play(true, null);
        _ctx.Log.Line("shown for a notice");
    }

    // ---- the keyboard (lib/features/clipboard.js reveal, lib/surface-gate.js watchOutside) ----

    /// Before the show: who has it now.
    void KeyboardBefore()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        uint pid = 0;
        if (fg != IntPtr.Zero) Win32.GetWindowThreadProcessId(fg, out pid);
        if (fg != _hwnd) _prev = pid == (uint)Environment.ProcessId ? IntPtr.Zero : fg;
    }

    /// 80 ms after the show: has it the keyboard? One more ask if not, 120 ms to settle, then the verdict.
    void KeyboardCheck(int open)
    {
        KeyboardDone();
        _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, KeyboardCheckMs, () =>
        {
            _kbTimer = null;
            if (!_shown || open != _seq) return;
            if (Win32.GetForegroundWindow() == _hwnd) { Opened("the keyboard"); return; }
            string how = _refuseKeys ? "Windows refused the foreground change" : Focus.Raise(_hwnd);
            _kbTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, KeyboardSettleMs, () =>
            {
                _kbTimer = null;
                if (!_shown || open != _seq) return;
                if (Win32.GetForegroundWindow() == _hwnd) { FocusFilter(); Opened("the keyboard on the second ask"); return; }
                Opened("no keyboard");
                KeyboardRefused(how.StartsWith("Windows", StringComparison.Ordinal) ? how : null);
            });
        });
    }

    void KeyboardRefused(string? why)
    {
        _noKeyboard = true;
        Notice("No keyboard", ClipWords.NoKeyboard(why), KeyboardNoticeMs);
        _kbPoll = _ctx.Dispatcher.CreateTimer();
        _kbPoll.Interval = TimeSpan.FromMilliseconds(KeyboardWatchMs);
        _kbPoll.Tick += (_, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (Win32.GetForegroundWindow() == _hwnd) KeyboardArrived();
        };
        _kbPoll.Start();
        // the bar pop-ups' watch hears every press; a look at the buttons now and then missed one another program had read
        _outside ??= new PopupWatch(_ctx.Dispatcher, PressedAt, () => CloseWithoutKeys("Esc"), _ctx.Log.Line);
        _outside.Arm(_hwnd);
    }

    PopupWatch? _outside;   // presses and Esc anywhere, only while the panel has no keyboard

    void PressedAt(string button, Win32.POINT at)
    {
        FrameNative.GetWindowRect(_hwnd, out var w);
        if (at.X < w.Left || at.X >= w.Right || at.Y < w.Top || at.Y >= w.Bottom) CloseWithoutKeys("a click outside");
    }

    void CloseWithoutKeys(string why)
    {
        if (!_shown || !_noKeyboard) return;
        KeyboardDone();
        _ctx.Log.Line("closing without the keyboard: " + why);
        _ = _ctx.CallAsync("clipboard.close");
    }

    /// A click in it, or Windows gave it late: the note goes and the watch stops.
    void KeyboardArrived()
    {
        FocusFilter();
        if (!_noKeyboard) return;
        KeyboardDone();
        NoticeOff();
        _ctx.Log.Line("the keyboard arrived");
    }

    void KeyboardDone()
    {
        _kbTimer?.Stop(); _kbTimer = null;
        _kbPoll?.Stop(); _kbPoll = null;
        _outside?.Disarm();
        _noKeyboard = false;
    }

    /// The close: back to the window that had it, only while the panel still holds it. Not after a paste (the sidecar brings
    /// that window forward itself) and not for a game. Windows' own taskbar is never handed it.
    void KeyboardBack(string why)
    {
        KeyboardDone();
        IntPtr prev = _prev;
        _prev = IntPtr.Zero;
        if (why is "paste" or "rest" or "stop" || prev == IntPtr.Zero || !_takeKeys || Win32.GetForegroundWindow() != _hwnd) return;
        if (!Win32.IsWindow(prev) || !Win32.IsWindowVisible(prev) || Win32.IsCloaked(prev)) { _ctx.Log.Line("the keyboard was not handed back: the window that had it is gone or hidden"); return; }
        if (Win32.ClassName(prev) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") { _ctx.Log.Line("the keyboard was not handed back: Windows' taskbar had it"); return; }
        _ctx.Log.Line(Win32.SetForegroundWindow(prev) ? "gave the keyboard back to the window that had it" : "Windows refused to hand the keyboard back to the window that had it");
    }
}
