using Mantle.Core.Features.GameMode;

namespace Mantle.Core.Features.BarShell;

/// <summary>May a hidden window take the front for a moment now, to be made ready ahead of time? Not from a game or anything
/// else full screen: it minimizes or drops out of full screen, and handing the front back does not undo that. Not from a window
/// of Mantle's own either: a pop-up that loses the front closes.</summary>
public static class FrontHold
{
    /// <summary>Why not now, or null: nothing is in the way. What could not be read counts as in the way.</summary>
    public static string? Why(FrontWindow f)
    {
        if (f.Error != null) return "Mantle could not tell what is in front";
        if (f.Self) return "a window of Mantle's own is in front";
        if (f.Pid == 0) return null;
        if (GameModePlan.DetectGame(new GameFg(f.Pid, f.Exe, f.Title), null).How == "known") return "a game is in front";
        return f.Fullscreen ? "a full-screen app is in front" : null;
    }
}
