namespace Mantle.Core.Features.Snap;

/// <summary>
/// Which window coming to the front is a click-away from the picker or Snap Assist (SNAP-072, 086), told by WHICH window it
/// is. The surface hands in the window that is really in front at that moment, never what an event claims: an event can be
/// about a window that has left the front again, and WinUI's own Deactivated only speaks of its own thread.
/// <list type="bullet">
/// <item>None, the panel itself and every other window of Mantle's never count.</item>
/// <item>While the panel is opening (it has asked for the keyboard and not had it yet) the window that was in front before
/// does not count either: Windows may refuse the first ask, and that window then still has the front for a moment.</item>
/// <item>Any other window is a click-away at once, while the panel opens and after.</item>
/// <item>Once the panel has had the keyboard, the window that was in front before counts like any other.</item>
/// </list>
/// Windows are numbers here; nothing asks Windows anything.
/// </summary>
public sealed class SnapFront
{
    readonly uint _own;
    long _panel, _before;
    bool _asking;

    public SnapFront(uint ownProcess) => _own = ownProcess;

    /// True from <see cref="Open"/> until the panel is seen in front with its asking over.
    public bool Opening { get; private set; }

    /// The panel is about to ask for the keyboard. before = the window in front now (0 = none).
    public void Open(long panel, long before) => (_panel, _before, _asking, Opening) = (panel, before, true, true);

    /// The asking is over. front = the window in front now. True = the panel has the keyboard.
    public bool Asked(long front)
    {
        _asking = false;
        return Holds(front);
    }

    /// True when the panel is the window in front. Opening ends here, but never in the middle of the asking: the front can
    /// still change hands before that is done.
    public bool Holds(long front)
    {
        bool holds = _panel != 0 && front == _panel;
        if (holds && !_asking) Opening = false;
        return holds;
    }

    /// Something about the front changed. front = the window in front now, process = whose it is. True = the panel closes.
    public bool ClickedAway(long front, uint process)
    {
        if (_panel == 0 || front == 0 || Holds(front) || process == _own) return false;
        return !(Opening && front == _before);
    }

    /// The panel is gone: nothing is a click-away until the next <see cref="Open"/>.
    public void Closed() => (_panel, _before, _asking, Opening) = (0, 0, false, false);
}
