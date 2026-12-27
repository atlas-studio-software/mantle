namespace Mantle.Core.Features.Unfold;

/// <summary>
/// Whether the overlay may be on the screen, for calls from any thread. A show takes its turn and says it is wanted in one
/// step: a hide lands wholly before it (the show goes on) or wholly after it (the show comes to nothing, and nothing is
/// left wanted). In two steps a hide could land between them and leave "wanted" standing with no window shown.
/// </summary>
public sealed class UnfoldGate
{
    readonly object _lock = new();
    int _turn;
    bool _wanted;

    public bool Wanted { get { lock (_lock) return _wanted; } }
    /// The turn this show belongs to, for <see cref="Holds"/>.
    public int Show() { lock (_lock) { _wanted = true; return _turn; } }
    /// Every show from before comes to nothing.
    public int Off() { lock (_lock) { _wanted = false; return ++_turn; } }
    /// No hide came since.
    public bool Holds(int turn) { lock (_lock) return _turn == turn; }
}
