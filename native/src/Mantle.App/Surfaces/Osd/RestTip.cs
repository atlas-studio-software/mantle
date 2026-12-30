using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Mantle.App.Surfaces.Osd;

/// <summary>
/// A tooltip of the volume pop-up's, opened from here once the pointer has rested on its owner. Left to WinUI, no tooltip
/// ever opened in this window and the pointer was taken off its owner for a moment twice a second (Osd.OsdPanelTests), so a
/// leave counts only when the pointer stays away, and the tooltip is on its owner only while it shows. UI thread.
/// </summary>
internal sealed class RestTip
{
    const int RestMs = 800, AwayMs = 80;
    static RestTip? _up;   // the one that shows

    readonly FrameworkElement _on;
    readonly DispatcherQueue _q;
    DispatcherQueueTimerHandle? _rest, _away;
    string _words = "";

    public ToolTip Tip { get; } = new();

    public RestTip(FrameworkElement on, DispatcherQueue q)
    {
        _on = on; _q = q;
        on.PointerEntered += (_, e) => { if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch) Here(); };
        on.PointerExited += (_, _) => { _away?.Dispose(); _away = new DispatcherQueueTimerHandle(_q, AwayMs, Close); };
        on.PointerCanceled += (_, _) => Close();
        on.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Close()), true);
        on.Unloaded += (_, _) => { if (!on.IsLoaded) Close(); };   // a list drawn again takes its rows out and puts them back at once
    }

    /// Its words; none: no tooltip.
    public void Says(string words)
    {
        if (words == _words) return;
        _words = words;
        if (words.Length == 0) Close();
        else if (ReferenceEquals(_up, this)) Tip.Content = words;
    }

    void Here()
    {
        _away?.Dispose(); _away = null;
        if (!ReferenceEquals(_up, this)) _rest ??= new DispatcherQueueTimerHandle(_q, RestMs, Open);
    }

    void Open()
    {
        _rest = null;
        if (_words.Length == 0 || !_on.IsLoaded) return;
        _up?.Close();
        _up = this;
        Tip.Content = _words;
        ToolTipService.SetToolTip(_on, Tip);
        Tip.IsOpen = true;
    }

    void Close()
    {
        _away?.Dispose(); _away = null;
        _rest?.Dispose(); _rest = null;
        if (!ReferenceEquals(_up, this)) return;
        _up = null;
        Tip.IsOpen = false;
        // taken off its owner a moment later: a tooltip changed while a pointer event is on its way ends the app
        _q.PostUi("a volume tooltip", () => { if (!ReferenceEquals(_up, this)) ToolTipService.SetToolTip(_on, null); });
    }

    /// The pop-up goes away: nothing may stay over an empty place.
    public static void CloseAny() => _up?.Close();
}
