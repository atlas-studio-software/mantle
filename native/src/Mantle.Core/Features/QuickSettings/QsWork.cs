namespace Mantle.Core.Features.QuickSettings;

/// <summary>
/// The open list of quick settings and what is under way in it (qs-more.js S: a view's state is made when it opens and
/// dropped when it closes). An answer that comes after the list was left belongs to nobody, so whatever it was to end is
/// ended by leaving: otherwise the next list would wait for it for good, with its buttons off.
/// </summary>
public sealed class QsWork
{
    /// wifi | bt | sound | more; null = the main view.
    public string? View { get; private set; }
    /// Goes up with every list opened or left: an answer holds the one it was asked in.
    public int Gen { get; private set; }

    public bool Scanning { get; set; }
    /// The network Mantle connects or disconnects.
    public (string Key, string What)? Wifi { get; set; }
    public (string Id, string What)? Bt { get; set; }
    /// The sound output Mantle switches to.
    public string? Output { get; set; }

    public void Enter(string view) { Gone(); View = view; }
    public void Leave() { Gone(); View = null; }

    /// Is the list this was asked in still the open one?
    public bool Alive(int gen, string view) => gen == Gen && View == view;

    void Gone() { Gen++; Scanning = false; Wifi = null; Bt = null; Output = null; }
}
