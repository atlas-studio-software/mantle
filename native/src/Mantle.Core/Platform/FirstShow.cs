namespace Mantle.Core.Platform;

/// Who may put a window in front, and when.
public enum FrontKind
{
    /// It never takes a key: the volume pop-up, the bar, the desktop's menu, the record panel.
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

/// <summary>One window's first show. WinUI takes keys into a window only after Activate() ran on it once (TOP-221), and that call
/// puts the window in front, if only for a moment: enough to throw a full-screen game out. So a window nobody asked keys of is
/// shown without it, and the call is made when a person asks.</summary>
public sealed class FirstShow(FrontKind kind)
{
    bool _shown, _activated;

    public FrontKind Kind { get; } = kind;

    public ShowRoad Show()
    {
        if (_shown) return ShowRoad.AgainInactive;
        _shown = true;
        if (Kind != FrontKind.AtShow) return ShowRoad.FirstInactive;
        _activated = true;
        return ShowRoad.FirstActive;
    }

    /// A person asks for the keyboard. True once: this window still needs its Activate().
    public bool Asked()
    {
        if (!_shown || _activated || Kind == FrontKind.Never) return false;
        return _activated = true;
    }
}
