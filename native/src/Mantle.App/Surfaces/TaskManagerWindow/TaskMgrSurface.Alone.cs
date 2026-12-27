using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Surfaces.TaskManagerWindow;

/// <summary>A page may take the whole window (the graph summary view and the summary view of Performance): the rail, the search
/// box, the page's title row and the foot step aside. The thin header stays, so the window can still be moved and closed.</summary>
internal sealed partial class TaskMgrSurface
{
    bool _aloneDrawn;

    void DrawAlone()
    {
        bool alone = _shell?.Alone == true;
        if (!alone && !_aloneDrawn) return;
        bool moved = alone != _aloneDrawn;
        _aloneDrawn = alone;
        var show = alone ? Visibility.Collapsed : Visibility.Visible;
        _railHost.Visibility = _railBtn.Visibility = _findPlate.Visibility = show;
        if (alone) { _railCatch.Visibility = Visibility.Collapsed; _railCol.Width = new GridLength(8); }
        else DrawRail();
        if (!moved) return;
        if (_bar.Parent is Grid top && top.Parent is Grid page)
        {
            top.Visibility = show;
            page.RowDefinitions[0].Height = new GridLength(alone ? 0 : 40);
        }
        _body.RowDefinitions[2].Height = new GridLength(alone ? 8 : 32);
        foreach (var foot in _body.Children.OfType<FrameworkElement>().Where(e => Grid.GetRow(e) == 2)) foot.Visibility = show;
        _root.DispatcherQueue.TryEnqueue(() => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || _closing) return; DragRegions(); if (_shell?.Asks.Now == null) FocusPage(); });
    }
}
