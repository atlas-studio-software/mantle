namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>A page that can fill the window by itself (Windows' summary views).</summary>
public interface IAlonePage
{
    /// True = the rail, the search box, the page's own title line and the foot are away. The page says when to draw again
    /// the way it says everything, and it needs its own way back (Esc).
    bool Alone { get; }
}

public sealed partial class TaskShell
{
    public bool Alone => Page is IAlonePage { Alone: true };
}
