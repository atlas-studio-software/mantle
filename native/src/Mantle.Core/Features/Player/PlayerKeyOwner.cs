namespace Mantle.Core.Features.Player;

/// <summary>
/// Whether a button owns the keys that press it. One the keyboard was brought to does: Tab to it, then Space or Enter. One that only has
/// the focus because the mouse was last there does not, and Space plays and pauses as everywhere else in the player.
/// </summary>
public sealed class PlayerKeyOwner
{
    object? _quiet;
    /// <summary>The mouse was used last, not a key.</summary>
    public bool Mouse { get; private set; }

    /// <summary>A mouse button went down while <paramref name="button"/> had the focus (null: no button had it).</summary>
    public void MouseDown(object? button) { Mouse = true; _quiet = button; }

    /// <summary>A key went down while <paramref name="focused"/> had the focus.</summary>
    public void KeyDown(object? focused) { Mouse = false; if (!ReferenceEquals(focused, _quiet)) _quiet = null; }

    /// <summary>A menu or a dialog closes and hands the focus back. True when the mouse opened or closed it: <paramref name="to"/> then takes no keys.</summary>
    public bool GiveBack(object? to, bool openedByMouse)
    {
        bool quiet = Mouse || openedByMouse;
        _quiet = quiet ? to : null;
        return quiet;
    }

    public bool Owns(object button) => !ReferenceEquals(button, _quiet);
}
