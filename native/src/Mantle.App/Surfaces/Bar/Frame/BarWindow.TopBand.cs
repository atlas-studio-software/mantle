// BarWindow.TopBand.cs - the bar is an always-on-top window (BAR-031, BAR-078). At some starts Windows answers "done" to
// SetWindowPos(HWND_TOPMOST) and leaves WS_EX_TOPMOST off. Shell/Windows/TopKeeper.cs reads it back, asks in another way and,
// when that did not work either, again later. The other way round happens too: the bit is on and the bar lies under an ordinary window. So once the
// bit is there, one look is taken at what lies over the bar (CheckOnTop, which raises it).
using Mantle.App.Shell.Windowing;
using Microsoft.UI.Dispatching;

namespace Mantle.App;

public sealed partial class BarWindow
{
    TopKeeper? _top;

    void EnterTopBand(string why) => (_top ??= new TopKeeper(_hwnd, DispatcherQueue, "the bar", Host.Log.Line,
        // after the bar's first layout, so its islands are where they stay
        w => DispatcherQueue.PostUi("bar on top", DispatcherQueuePriority.Low, () => CheckOnTop(w)))).Ask(why);
}
