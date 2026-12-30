namespace Mantle.Core.Platform;

/// Who may put a window in front, and when.
public enum FrontKind
{
    /// It never takes a key: the volume pop-up, the bar, the desktop's menu.
    Never,
    /// It takes keys once a person asks for them (a click on it, "/" in a pop-up), never because it was shown.
    WhenAsked,
    /// A person opened it to type in it, so it comes to the front as it opens.
    AtShow,
}

public enum ShowRoad
{
    /// Drawn for the first time, and left out of the front.
    FirstInactive,
    /// Drawn for the first time and put in front.
    FirstActive,
    /// Up again, the front left alone.
    AgainInactive,
}

/// <summary>One window's first show. WinUI's Activate() both draws a window and puts it in front, if only for a moment: enough to
/// throw a full-screen game out. So a window nobody asked keys of is shown without it, and never needs it afterwards: a window
/// that was never activated hears its keys like any other once it is in front with the focus on its input window (KeysRule).</summary>
public sealed class FirstShow(FrontKind kind)
{
    bool _shown;

    public FrontKind Kind { get; } = kind;

    public ShowRoad Show()
    {
        if (_shown) return ShowRoad.AgainInactive;
        _shown = true;
        return Kind == FrontKind.AtShow ? ShowRoad.FirstActive : ShowRoad.FirstInactive;
    }
}
