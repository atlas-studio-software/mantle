namespace Mantle.Core.Features.Snap;

/// <summary>
/// The rule of <see cref="SnapFront"/> for a pop-up that closes when another window takes the keyboard (Quick notes, the
/// clipboard panel, the Project pop-up): it is told which window is really in front, never what an event claims. Three
/// things differ from the window layouts:
/// <list type="bullet">
/// <item>Mantle's own other windows count like any other: a press on the bar or the desktop closes these pop-ups.</item>
/// <item>Only a pop-up that has had the keyboard can lose it. One shown without it (a notice, a refused ask) stays.</item>
/// <item>A loss is told once, until the pop-up has the keyboard again.</item>
/// </list>
/// Nothing in front (a hand-over between two windows, the lock screen) is never a loss. Windows are numbers here.
/// </summary>
public sealed class PopupFront
{
    readonly SnapFront _rule = new(0);
    bool _had;

    /// The pop-up is about to ask for the keyboard. before = the window in front now (0 = none).
    public void Open(long popup, long before)
    {
        _had = false;
        _rule.Open(popup, before);
    }

    /// The asking is over. front = the window in front now. True = the pop-up has the keyboard.
    public bool Asked(long front) => Had(_rule.Asked(front));

    /// True when the pop-up is the window in front.
    public bool Holds(long front) => Had(_rule.Holds(front));

    /// Something about the front changed. front = the window in front now, process = whose it is. True = the pop-up closes.
    public bool Away(long front, uint process)
    {
        if (Holds(front) || !_had || !_rule.ClickedAway(front, process)) return false;
        _had = false;
        return true;
    }

    /// The pop-up is gone: nothing is a loss until the next <see cref="Open"/>.
    public void Closed()
    {
        _had = false;
        _rule.Closed();
    }

    bool Had(bool holds)
    {
        if (holds) _had = true;
        return holds;
    }
}
