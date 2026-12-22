using System;

namespace Mantle.App;

/// <summary>The bar's Start button opens and closes the launcher (ui/bar: launcher.toggle, LAU-260). Wired by App's launcher block.
/// The bar never takes the keyboard, so a click on it is no "blur" for an open launcher: the toggle sees it open and closes it.</summary>
public sealed partial class BarWindow
{
    Action? _startToggle;

    internal void WireStart(Action toggle)
    {
        if (_startToggle == null)
            StartBtn.Click += (_, _) => { Popups?.Close("the Start button was pressed"); _startToggle?.Invoke(); };
        _startToggle = toggle;
    }
}
