namespace Mantle.Core.Features.TopBar;

/// <summary>
/// The strip note for a refused press on the notes button (TOP-174, ui/topbar/topbar.js toolClick): every refused press says
/// why, not only the first one. Someone who presses again has seen nothing happen and wants the reason as much as before. So
/// this keeps no memory of what was said.
/// </summary>
public static class NotesRefusalNote
{
    public const string Prefix = "Quick notes: ";
    /// The words when the refusal carried no reason.
    public const string NoReason = "the pad did not open, and no reason came back";

    /// The note for one press: null when the pad opened or closed as asked, else "Quick notes: " and the reason.
    public static string? For(bool ok, string? why) => ok ? null : Prefix + (string.IsNullOrEmpty(why) ? NoReason : why);
}
