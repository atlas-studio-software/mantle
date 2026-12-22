using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Mantle.App;

/// <summary>The bar's Start button opens and closes the launcher (ui/bar: launcher.toggle, LAU-260). Wired by App's launcher block.
/// The press itself can take the keyboard off an open launcher, which closes it before the click arrives: that click has done
/// its job and must not open the launcher again (lib/surface-gate.js "the same click closed it").</summary>
public sealed partial class BarWindow
{
    Action? _startToggle;
    long _startPressAt = -1;

    internal void WireStart(Action toggle)
    {
        if (_startToggle == null)
        {
            StartBtn.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _startPressAt = Environment.TickCount64), true);
            StartBtn.Click += (_, _) =>
            {
                long press = _startPressAt;
                _startPressAt = -1;
                Popups?.Close("the Start button was pressed");
                if (Mantle.Core.Features.Launcher.SameClick.Closed(press, Surfaces.Launcher.LauncherSurface.ClickedAwayAt)) { Surfaces.Launcher.LauncherSurface.ClickedAwayUsed(); Host.Log.Line("launcher: the Start button: this click has already closed it"); return; }
                _startToggle?.Invoke();
            };
        }
        _startToggle = toggle;
    }
}
